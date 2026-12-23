using System.Globalization;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace PlantUMESReleaseConsole;

internal static class ServiceChecks
{
    public static async Task<HealthResult> ReadAsync(SshClient client, HealthTarget target, CancellationToken token)
    {
        if (!ValidUnit(target.Service))
            return new HealthResult(HealthChecks.Connected, HealthReading.Unknown("服务名无效"));
        const string fields = "LoadState,ActiveState,WorkingDirectory,ExecStart";
        var output = await RunAsync(client, $"systemctl show --no-pager --property={fields} -- {target.Service}", token);
        var state = ReadState(output);
        LicenseReading? license = null;
        if (target.HasLicense)
        {
            try
            {
                license = await ReadLicenseAsync(client, target.Group, output, token);
            }
            catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or IOException or TimeoutException)
            {
                license = new LicenseReading(null, default, "", "授权读取失败");
            }
        }
        return new HealthResult(HealthChecks.Connected, state, license);
    }

    internal static bool ValidUnit(string name) => !string.IsNullOrWhiteSpace(name) &&
        Regex.IsMatch(name, @"\A[A-Za-z0-9_][A-Za-z0-9_.:@-]*\z");

    private static string Field(string text, string name) =>
        text.Split('\n').FirstOrDefault(line => line.StartsWith(name + "=", StringComparison.Ordinal))
            ?[(name.Length + 1)..].Trim() ?? "";

    internal static HealthReading ReadState(string output)
    {
        if (Field(output, "LoadState") == "not-found") return new("服务不存在", HealthLevel.Error);
        return Field(output, "ActiveState") switch
        {
            "active" => new("运行中", HealthLevel.Normal),
            "inactive" => new("已停止", HealthLevel.Error),
            "failed" => new("启动失败", HealthLevel.Error),
            "activating" or "reloading" => new("启动中", HealthLevel.Warning),
            "deactivating" => new("停止中", HealthLevel.Warning),
            _ => HealthReading.Unknown()
        };
    }

    internal static IEnumerable<string> LicensePaths(HealthGroup group, string properties)
    {
        var work = Field(properties, "WorkingDirectory").TrimEnd('/');
        var exec = Regex.Match(Field(properties, "ExecStart"), @"\bpath=([^;]+?)\s*;").Groups[1].Value;
        var dir = exec.LastIndexOf('/') > 0 ? exec[..exec.LastIndexOf('/')] : "";
        var relative = group == HealthGroup.Admin ? "lic/license.lic" : "licenses/license.key";
        foreach (var entry in new[] { work, dir }.Distinct())
        {
            if (!AbsolutePath(entry)) continue;
            var root = entry.EndsWith("/bin", StringComparison.Ordinal) ? entry[..^4] : entry;
            if (root.Length > 0) yield return $"{root}/{relative}";
        }
    }

    private static bool AbsolutePath(string path) =>
        path.StartsWith('/') && path.Length > 1 && !path.Any(char.IsControl) && !path.Split('/').Contains("..");

    private static string Quote(string path) => "'" + path.Replace("'", "'\"'\"'") + "'";

    private static async Task<LicenseReading> ReadLicenseAsync(SshClient client, HealthGroup group,
        string properties, CancellationToken token)
    {
        var key = group == HealthGroup.Admin ? "EXPIRE_DATE" : "limit.date";
        foreach (var path in LicensePaths(group, properties).Distinct())
        {
            // 只取日期，授权正文和签名不传回控制台。
            var file = Quote(path);
            var script = $$"""
                if test -f {{file}}; then
                  date +%F
                  awk -F '[=:]' '{gsub(/[[:space:]]/, "", $1); if ($1=="{{key}}") {gsub(/[[:space:]]/, "", $2); print substr($2,1,10); exit} }' {{file}}
                fi
                """;
            var dates = await RunAsync(client, script, token);
            if (dates.Length != 0) return ParseLicense(dates, path);
        }
        return new LicenseReading(null, default, "", "路径待确认");
    }

    internal static LicenseReading ParseLicense(string dates, string path)
    {
        var lines = dates.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        static bool Parse(string value, out DateOnly date) =>
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        return lines.Length == 2 && Parse(lines[0], out var today) && Parse(lines[1], out var expiry)
            ? new LicenseReading(expiry, today, path)
            : new LicenseReading(null, default, path, "日期无法读取");
    }

    internal static async Task ReadDiskAsync(SshClient client, DatabaseHealth db, string path, CancellationToken token)
    {
        if (!AbsolutePath(path)) return;
        var text = await RunAsync(client, $"LC_ALL=C df -Pk -- {Quote(path)}", token);
        var values = text.Split('\n').Last().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (values.Length >= 6 && long.TryParse(values[2], out var used) && long.TryParse(values[3], out var free))
            db.Storage.Add(new SpaceUsage(values[5], used * 1024m, (used + free) * 1024m));
        else
            db.Archive.Add(new DbItem("挂载点", "无法读取空间", HealthLevel.Unknown));
    }

    private static async Task<string> RunAsync(SshClient client, string command, CancellationToken token)
    {
        using var query = client.CreateCommand(command);
        query.CommandTimeout = TimeSpan.FromSeconds(10);
        await query.ExecuteAsync(token);
        return query.Result.Trim();
    }
}
