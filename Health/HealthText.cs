using System.Text;

namespace PlantUMESReleaseConsole;

internal static class HealthText
{
    public static string Size(decimal bytes) => bytes >= 1024m * 1024 * 1024
        ? $"{bytes / (1024m * 1024 * 1024):0.##} GB"
        : $"{bytes / (1024m * 1024):0.##} MB";

    public static string Days(LicenseReading? license) => license?.Days switch
    {
        null => "—",
        < 0 => $"已过期 {-license.Days} 天",
        0 => "今天到期",
        _ => $"{license.Days} 天"
    };

    public static string Details(HealthTarget target, HealthResult? result)
    {
        var text = new StringBuilder();
        text.AppendLine($"{target.Group}    {target.Name}    {target.Host}");
        text.AppendLine($"服务    {target.Service}");
        if (result == null) return text.Append("未检查").ToString();
        text.AppendLine($"检查时间    {result.CheckedAt:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"SSH    {result.Ssh.Text}    状态    {result.State.Text}");
        if (result.License is { } lic)
        {
            text.AppendLine($"授权    {lic.Expiry?.ToString("yyyy-MM-dd") ?? lic.Problem}    {Days(lic)}");
            if (lic.Path.Length != 0) text.AppendLine($"授权文件    {lic.Path}");
        }
        if (result.Database is { } db)
        {
            if (db.TablespaceProblem != null) text.AppendLine($"表空间    {db.TablespaceProblem}");
            foreach (var t in db.Tablespaces)
                text.AppendLine($"{t.Name}    {Size(t.Used)} / {Size(t.Allocated)}    {t.Percent:0.0}%    自动扩展{t.AutoExtend}");
            foreach (var item in db.Archive) text.AppendLine($"{item.Name}    {item.Value}");
            foreach (var s in db.Storage) text.AppendLine($"{s.Name}    {Size(s.Used)} / {Size(s.Total)}");
            text.AppendLine($"{db.TargetYear} 年分区    {db.PartitionProblem ?? $"{db.Partitions.Count} 张表"}");
            foreach (var p in db.Partitions)
                text.AppendLine($"{p.Table}    {p.LastPartition}    {p.UpperBound}    {p.Coverage.Text}");
            foreach (var item in db.Maintenance) text.AppendLine($"{item.Name}    {item.Value}");
        }
        return text.ToString().TrimEnd();
    }
}
