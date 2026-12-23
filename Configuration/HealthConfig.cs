using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlantUMESReleaseConsole;

// 只读巡检目标单独解析，绝不合并到 Remote.Servers（发版清单）。
internal sealed class HealthConfig
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public HealthServer[] Admin { get; init; } = [];
    public HealthServer[] Ravencast { get; init; } = [];
    public JsonElement Mesap { get; init; }
    public HealthDatabase Db { get; init; } = new();
    public HealthThresholds Thresholds { get; init; } = new();

    public static HealthPlan Load(ReleaseWorkspace workspace, ReleaseConfig release)
    {
        var file = workspace.HealthConfigPath;
        var json = File.Exists(file) ? File.ReadAllText(file) : "{}";
        return Parse(json, release);
    }

    internal static HealthPlan Parse(string json, ReleaseConfig release)
    {
        var config = JsonSerializer.Deserialize<HealthConfig>(ReleaseConfig.StripHashCommentsForConfig(json), Options)
            ?? throw new InvalidDataException("健康检查配置不能为空");
        if (config.Admin == null || config.Ravencast == null || config.Db == null || config.Thresholds == null)
            throw new InvalidDataException("健康检查配置节不能为 null");
        if (config.Thresholds.LicenseWarningDays < 0 || config.Thresholds.TablespaceWarningPercent is <= 0 or > 100)
            throw new InvalidDataException("授权预警天数不能为负，表空间预警百分比须大于 0 且不超过 100");
        if (!string.Equals(config.Db.Source, "database.config", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("db.source 应为 database.config");

        var targets = new List<HealthTarget>();
        AddServers(targets, HealthGroup.Admin, config.Admin);
        AddServers(targets, HealthGroup.RavenCast, config.Ravencast);
        var servers = ReadMesapServers(config.Mesap);
        if (servers == null)
        {
            foreach (var server in release.Remote.EffectiveServers().Where(s => !string.IsNullOrWhiteSpace(s.Ssh.Host)))
                targets.Add(new HealthTarget(HealthGroup.MESAP, server.DisplayName, server.Ssh.Host,
                    server.ServiceName, server.Ssh));
        }
        else AddServers(targets, HealthGroup.MESAP, servers);

        var db = release.Database;
        targets.Add(new HealthTarget(HealthGroup.DB, config.Db.Name, db.Host, db.Database,
            config.Db.Ssh?.Connection(db.Host), db));
        return new HealthPlan(targets, servers == null, config.Thresholds);
    }

    // null 复用当前环境的发版清单，空数组则明确表示不检查任何 AP。
    private static HealthServer[]? ReadMesapServers(JsonElement section)
    {
        if (section.ValueKind == JsonValueKind.Undefined) return null;
        if (section.ValueKind == JsonValueKind.Object)
        {
            if (section.TryGetProperty("source", out var source))
            {
                if (source.ValueKind != JsonValueKind.String ||
                    !string.Equals(source.GetString(), "release.config", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("mesap.source 应为 release.config，使用独立清单时请省略 source");
                return null;
            }
            section.TryGetProperty("servers", out var servers);
            section = servers;
        }
        if (section.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("没有 source 时请提供 mesap.servers 数组");
        return section.Deserialize<HealthServer[]>(Options);
    }

    private static void AddServers(List<HealthTarget> targets, HealthGroup group, HealthServer[] servers)
    {
        foreach (var server in servers)
        {
            if (server?.Ssh == null || string.IsNullOrWhiteSpace(server.Ssh.Host) || string.IsNullOrWhiteSpace(server.ServiceName))
                throw new InvalidDataException($"{group} 节点需要 ssh.host 和 serviceName");
            var name = string.IsNullOrWhiteSpace(server.Name) ? server.Ssh.Host : server.Name;
            targets.Add(new HealthTarget(group, name, server.Ssh.Host, server.ServiceName, server.Ssh.Connection()));
        }
    }
}

internal sealed class HealthServer
{
    public string Name { get; init; } = "";
    public string ServiceName { get; init; } = "";
    public HealthSsh? Ssh { get; init; }
}

internal sealed class HealthSsh
{
    public string Host { get; init; } = "";
    public int Port { get; init; } = 22;
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string? PasswordEnv { get; init; }

    public SshConfig Connection(string? defaultHost = null) => new()
    {
        Host = string.IsNullOrWhiteSpace(Host) ? defaultHost ?? "" : Host,
        Port = Port,
        Username = Username,
        Password = string.IsNullOrWhiteSpace(PasswordEnv) ? Password :
            Environment.GetEnvironmentVariable(PasswordEnv) ?? ""
    };
}

internal sealed class HealthDatabase
{
    public string Name { get; init; } = "DB-01";
    public string Source { get; init; } = "database.config";
    public HealthSsh? Ssh { get; init; }
}

internal sealed class HealthThresholds
{
    public int LicenseWarningDays { get; init; } = 30;
    public int TablespaceWarningPercent { get; init; } = 85;
}
