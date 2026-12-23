using System.Data.Common;
using Oracle.ManagedDataAccess.Client;

namespace PlantUMESReleaseConsole;

internal static class DatabaseChecks
{
    public static async Task<HealthResult> ReadAsync(DatabaseConfig config, CancellationToken token)
    {
        try
        {
            using var connection = DatabaseConnectionFactory.Create(config);
            await connection.OpenAsync(token);
            using var ping = connection.CreateCommand();
            ping.CommandText = connection is OracleConnection ? "SELECT 1 FROM DUAL" : "SELECT 1";
            ping.CommandTimeout = 10;
            await ping.ExecuteScalarAsync(token);
            var db = new DatabaseHealth();
            if (connection is OracleConnection oracle)
                await new OracleHealthReader(oracle, db).ReadAsync(token);
            else
            {
                const string unsupported = "仅 Oracle 支持此检查";
                db.PartitionProblem = db.TablespaceProblem = unsupported;
                db.Archive.Add(new DbItem("归档模式", unsupported, HealthLevel.Pending));
            }
            return new HealthResult(HealthReading.Skipped, new("连接正常", HealthLevel.Normal), Database: db);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException or ArgumentException)
        {
            token.ThrowIfCancellationRequested();
            return new HealthResult(HealthReading.Skipped, new(Problem(ex), HealthLevel.Error));
        }
    }

    internal static string Problem(Exception ex) => ex switch
    {
        OracleException { Number: 942 or 1031 } => "视图不可用或权限不足",
        OracleException e => $"ORA-{e.Number:D5}",
        TimeoutException => "连接超时",
        ArgumentException => "配置有误",
        _ => "连接失败"
    };
}

// 每项只读取本次连接可见的数据。单个系统视图不可用不应掩盖其他查询结果。
internal sealed partial class OracleHealthReader(OracleConnection connection, DatabaseHealth health)
{
    public async Task ReadAsync(CancellationToken token)
    {
        await TryReadAsync(ReadTablespacesAsync, problem => health.TablespaceProblem = problem, token);
        await TryReadAsync(ReadArchiveAsync, problem => health.Archive.Add(new("归档模式", problem, HealthLevel.Unknown)), token);
        await TryReadAsync(ReadRecoveryAreaAsync, problem => health.Archive.Add(new("恢复区", problem, HealthLevel.Unknown)), token);
        await TryReadAsync(ReadPartitionsAsync, problem => health.PartitionProblem = problem, token);
        if (health.Partitions.Count != 0)
            await TryReadAsync(ReadJobsAsync, problem => health.Maintenance.Add(new("维护任务", problem, HealthLevel.Unknown)), token);
    }

    private static async Task TryReadAsync(Func<CancellationToken, Task> query, Action<string> failed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await query(token);
        }
        catch (Exception ex) when (ex is DbException or InvalidCastException or OverflowException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            failed(ex is DbException ? DatabaseChecks.Problem(ex) : "查询未完成");
        }
    }

    private async Task QueryAsync(string sql, Action<DbDataReader> collect, CancellationToken token)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 12;
        cmd.InitialLONGFetchSize = 1024; // 11g 的 HIGH_VALUE 是 LONG，按原文读取，不能执行其表达式。
        using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) collect(reader);
    }

    private static string Text(DbDataReader row, int index) => row.IsDBNull(index) ? "—" : row.GetString(index);

    private async Task ReadTablespacesAsync(CancellationToken token)
    {
        const string sql = """
            SELECT f.tablespace_name, f.file_name, f.bytes, f.maxbytes, f.autoextensible,
                   f.bytes - NVL(s.free_bytes, 0)
            FROM dba_data_files f
            LEFT JOIN (SELECT file_id, SUM(bytes) free_bytes FROM dba_free_space GROUP BY file_id) s
              ON s.file_id = f.file_id
            WHERE f.online_status IN ('ONLINE', 'SYSTEM')
            UNION ALL
            SELECT f.tablespace_name, f.file_name, f.bytes, f.maxbytes, f.autoextensible, t.bytes_used
            FROM dba_temp_files f
            JOIN v$temp_space_header t ON t.file_id = f.file_id AND t.tablespace_name = f.tablespace_name
            """;
        var files = new List<(string Name, DataFile File, decimal Used)>();
        await QueryAsync(sql, r => files.Add((r.GetString(0), new DataFile(r.GetString(1), r.GetDecimal(2),
            r.GetDecimal(3), r.GetString(4) == "YES"), r.GetDecimal(5))), token);
        health.Tablespaces.AddRange(files.GroupBy(f => f.Name)
            .Select(g => new TablespaceUsage(g.Key, g.Sum(f => f.Used), g.Select(f => f.File).ToArray()))
            .OrderByDescending(t => t.Percent));
        if (files.Count == 0) health.TablespaceProblem = "未读到表空间";
    }

    private async Task ReadArchiveAsync(CancellationToken token)
    {
        await QueryAsync("SELECT log_mode FROM v$database", r =>
            health.Archive.Add(new("归档模式", r.GetString(0))), token);
        if (!health.Archive.Any(a => a.Value == "ARCHIVELOG")) return;

        await TryReadAsync(ct => QueryAsync("""
            SELECT destination, status
            FROM v$archive_dest
            WHERE target = 'PRIMARY' AND destination IS NOT NULL AND status <> 'INACTIVE'
            """, r =>
        {
            var path = r.GetString(0);
            var status = r.GetString(1);
            health.Archive.Add(new("归档目标", $"{path} · {status}",
                status == "VALID" ? HealthLevel.Normal : HealthLevel.Warning));
            if (path.StartsWith('/')) health.ArchiveDirectory ??= path;
        }, ct), problem => health.Archive.Add(new("归档目标", problem, HealthLevel.Unknown)), token);

        await TryReadAsync(ct => QueryAsync("""
            SELECT TO_CHAR(MAX(completion_time), 'YYYY-MM-DD HH24:MI:SS'),
                   NVL(SUM(CASE WHEN deleted = 'NO' AND status = 'A' THEN blocks * block_size ELSE 0 END), 0)
            FROM v$archived_log WHERE archived = 'YES' AND standby_dest = 'NO'
            """, r =>
        {
            health.Archive.Add(new("最近归档", Text(r, 0)));
            health.Archive.Add(new("本地归档副本", HealthText.Size(r.GetDecimal(1))));
        }, ct), problem => health.Archive.Add(new("归档记录", problem, HealthLevel.Unknown)), token);
    }

    private async Task ReadRecoveryAreaAsync(CancellationToken token)
    {
        await QueryAsync("SELECT name, space_used, space_limit, space_reclaimable FROM v$recovery_file_dest", r =>
        {
            if (r.IsDBNull(0)) return;
            var path = r.GetString(0);
            health.Archive.Add(new("恢复区目录", path));
            health.Archive.Add(new("可回收", HealthText.Size(r.GetDecimal(3))));
            health.Storage.Add(new("恢复区 FRA", r.GetDecimal(1), r.GetDecimal(2)));
            if (path.StartsWith('/')) health.ArchiveDirectory ??= path;
        }, token);
        if (health.Storage.Count == 0) health.Archive.Add(new("恢复区 FRA", "未配置", HealthLevel.Pending));
    }
}
