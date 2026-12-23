using System.Globalization;
using System.Text.RegularExpressions;

namespace PlantUMESReleaseConsole;

internal sealed partial class OracleHealthReader
{
    private async Task ReadPartitionsAsync(CancellationToken token)
    {
        const string sql = """
            SELECT p.table_name, p.partition_name, p.high_value, p.tablespace_name,
                   k.column_name, c.data_type, c.char_length, t.partitioning_type,
                   t.subpartitioning_type, t.partitioning_key_count, t.interval
            FROM user_tab_partitions p
            JOIN user_part_tables t ON t.table_name = p.table_name
            LEFT JOIN user_part_key_columns k ON k.name = p.table_name
              AND k.object_type = 'TABLE' AND k.column_position = 1
            LEFT JOIN user_tab_columns c ON c.table_name = p.table_name AND c.column_name = k.column_name
            ORDER BY p.table_name, p.partition_position
            """;
        var rows = new List<PartitionBoundary>();
        await QueryAsync(sql, r =>
        {
            var supported = Text(r, 7) == "RANGE" && Text(r, 8) == "NONE" && r.GetInt32(9) == 1 &&
                r.IsDBNull(10) && Text(r, 5) == "VARCHAR2" && r.GetInt32(6) == 14;
            rows.Add(new PartitionBoundary(r.GetString(0), r.GetString(1), Text(r, 2).Trim(),
                Text(r, 3), $"{Text(r, 4)} · {Text(r, 5)}", supported));
        }, token);
        foreach (var table in rows.GroupBy(p => p.Table))
            health.Partitions.Add(PartitionBoundary.Evaluate(table.ToArray(), health.TargetYear));
        health.Partitions.Sort((a, b) => b.Coverage.Level.CompareTo(a.Coverage.Level));
    }

    private async Task ReadJobsAsync(CancellationToken token)
    {
        const string sql = """
            SELECT object_name, status FROM user_objects
            WHERE object_type = 'PROCEDURE' AND object_name IN ('P_ADD_YEAR_PARTITIONS', 'CREATE_PARTITION')
            """;
        await QueryAsync(sql, r => health.Maintenance.Add(new("存储过程", $"{Text(r, 0)} · {Text(r, 1)}",
            Text(r, 1) == "VALID" ? HealthLevel.Normal : HealthLevel.Error)), token);
        if (health.Maintenance.Count == 0)
            health.Maintenance.Add(new("存储过程", "未找到约定的维护过程", HealthLevel.Unknown));

        var before = health.Maintenance.Count;
        await QueryAsync("""
            SELECT j.job_name, j.enabled, j.state,
                   TO_CHAR(j.last_start_date AT TIME ZONE '+08:00', 'YYYY-MM-DD HH24:MI'),
                   TO_CHAR(j.next_run_date AT TIME ZONE '+08:00', 'YYYY-MM-DD HH24:MI'),
                   (SELECT MAX(d.status) KEEP (DENSE_RANK LAST ORDER BY d.log_id)
                    FROM user_scheduler_job_run_details d WHERE d.job_name = j.job_name)
            FROM user_scheduler_jobs j
            WHERE j.job_name IN ('JOB_ADD_YEAR_PARTITIONS', 'JOB_CSRTDETDAT_YEAR_PART')
               OR UPPER(j.job_action) LIKE '%CREATE_PARTITION%'
            """, r =>
        {
            var enabled = Text(r, 1) == "TRUE";
            var last = Text(r, 5);
            health.Maintenance.Add(new("Scheduler", $"{Text(r, 0)} · {Text(r, 2)}",
                enabled ? HealthLevel.Normal : HealthLevel.Warning));
            health.Maintenance.Add(new("上次执行", $"{Text(r, 3)} · {last}",
                last == "FAILED" ? HealthLevel.Error : HealthLevel.Normal));
            health.Maintenance.Add(new("下次执行", Text(r, 4)));
        }, token);
        await QueryAsync("""
            SELECT job, broken, TO_CHAR(last_date,'YYYY-MM-DD HH24:MI'), TO_CHAR(next_date,'YYYY-MM-DD HH24:MI')
            FROM user_jobs WHERE UPPER(what) LIKE '%CREATE_PARTITION%'
            """, r =>
        {
            var broken = Text(r, 1) == "Y" || Text(r, 3).StartsWith("4000") || r.IsDBNull(2);
            health.Maintenance.Add(new("DBMS_JOB", $"{r.GetInt32(0)} · {(broken ? "需核对" : "已启用")}",
                broken ? HealthLevel.Warning : HealthLevel.Normal));
            health.Maintenance.Add(new("上次执行", Text(r, 2)));
            health.Maintenance.Add(new("下次执行", Text(r, 3)));
        }, token);
        if (health.Maintenance.Count == before)
            health.Maintenance.Add(new("维护任务", "未找到约定的任务", HealthLevel.Unknown));
    }
}

internal sealed record PartitionBoundary(string Table, string Name, string Upper, string Space, string Key, bool Supported)
{
    public static PartitionReading Evaluate(IReadOnlyList<PartitionBoundary> ordered, int year)
    {
        var last = ordered[^1];
        PartitionReading Result(string title, HealthLevel level) =>
            new(last.Table, last.Name, last.Upper.Trim('\''), last.Space, last.Key, new(title, level));

        // 只判定现场约定的单列时间字符串分区。不能用 P2027 等名字代替实际边界。
        if (!last.Supported || last.Upper == "MAXVALUE") return Result("需核对", HealthLevel.Unknown);
        var bounds = new List<DateTime>();
        foreach (var p in ordered)
        {
            if (!DateTime.TryParseExact(p.Upper.Trim('\''), "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value)) return Result("需核对", HealthLevel.Unknown);
            bounds.Add(value);
        }
        var start = new DateTime(year, 1, 1);
        var end = start.AddYears(1);
        if (bounds[^1] < end) return Result("未覆盖", HealthLevel.Error);
        return bounds.Contains(start) && bounds.Contains(end)
            ? Result("已覆盖", HealthLevel.Normal)
            : Result("需核对", HealthLevel.Unknown);
    }
}
