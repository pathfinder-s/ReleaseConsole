namespace PlantUMESReleaseConsole;

internal enum HealthGroup { Admin, RavenCast, MESAP, DB }
internal enum HealthLevel { Pending, Normal, Unknown, Warning, Error }

internal sealed record HealthPlan(IReadOnlyList<HealthTarget> Targets, bool UsesRelease, HealthThresholds Thresholds);

internal sealed record HealthTarget(HealthGroup Group, string Name, string Host, string Service,
    SshConfig? Ssh, DatabaseConfig? Database = null)
{
    public bool HasLicense => Group is HealthGroup.Admin or HealthGroup.RavenCast;
}

internal sealed record HealthReading(string Text, HealthLevel Level)
{
    public static HealthReading Pending { get; } = new("未检查", HealthLevel.Pending);
    public static HealthReading Skipped { get; } = new("未配置", HealthLevel.Pending);
    public static HealthReading Unknown(string text = "未知") => new(text, HealthLevel.Unknown);
}

internal sealed record LicenseReading(DateOnly? Expiry, DateOnly Today, string Path, string Problem = "")
{
    public int? Days => Expiry?.DayNumber - Today.DayNumber;
    public HealthLevel Level(int warningDays) => Days switch
    {
        null => HealthLevel.Unknown,
        < 0 => HealthLevel.Error,
        var days when days <= warningDays => HealthLevel.Warning,
        _ => HealthLevel.Normal
    };
}

internal sealed record HealthResult(HealthReading Ssh, HealthReading State, LicenseReading? License = null,
    DatabaseHealth? Database = null)
{
    public DateTime CheckedAt { get; } = DateTime.Now;

    public HealthLevel Level(HealthThresholds limits) => new[]
    {
        Ssh.Level, State.Level, License?.Level(limits.LicenseWarningDays) ?? HealthLevel.Pending,
        Database?.Level(limits.TablespaceWarningPercent) ?? HealthLevel.Pending
    }.Max();
}

internal sealed record DataFile(string Name, decimal Bytes, decimal MaxBytes, bool AutoExtend);

internal sealed record TablespaceUsage(string Name, decimal Used, IReadOnlyList<DataFile> Files)
{
    public decimal Allocated => Files.Sum(f => f.Bytes);
    public decimal Limit => Files.Sum(f => f.AutoExtend ? Math.Max(f.Bytes, f.MaxBytes) : f.Bytes);
    public decimal Percent => Allocated > 0 ? Used * 100m / Allocated : 0;
    public string AutoExtend => Files.All(f => f.AutoExtend) ? "已开启" :
        Files.Any(f => f.AutoExtend) ? "部分开启" : "已关闭";
}

internal sealed record SpaceUsage(string Name, decimal Used, decimal Total);
internal sealed record DbItem(string Name, string Value, HealthLevel Level = HealthLevel.Normal);
internal sealed record PartitionReading(string Table, string LastPartition, string UpperBound,
    string Tablespace, string Key, HealthReading Coverage);

internal sealed class DatabaseHealth
{
    public int TargetYear { get; init; } = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Year + 1;
    public List<TablespaceUsage> Tablespaces { get; } = [];
    public List<DbItem> Archive { get; } = [];
    public List<SpaceUsage> Storage { get; } = [];
    public List<PartitionReading> Partitions { get; } = [];
    public List<DbItem> Maintenance { get; } = [];
    public string? TablespaceProblem { get; set; }
    public string? PartitionProblem { get; set; }
    public string? ArchiveDirectory { get; set; }

    public HealthLevel Level(int warningPercent)
    {
        var level = TablespaceProblem != null || PartitionProblem != null ? HealthLevel.Unknown : HealthLevel.Normal;
        if (Tablespaces.Any(s => s.Percent >= warningPercent)) level = HealthLevel.Warning;
        return Archive.Concat(Maintenance).Select(i => i.Level)
            .Concat(Partitions.Select(p => p.Coverage.Level)).Append(level).Max();
    }
}
