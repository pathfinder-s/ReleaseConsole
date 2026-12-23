namespace PlantUMESReleaseConsole;

public enum ProfileType { DEV, TEST, SIT, UAT, PROD }

/// <summary>一个发版任务固定使用同一套配置和同一组运行目录。</summary>
public sealed class ReleaseWorkspace
{
    internal const string DefaultId = "default";

    internal ReleaseWorkspace(string baseDirectory, string profileId, string? name = null, ProfileType? type = null)
    {
        ProfileId = profileId;
        Type = type ?? InferType(profileId);
        DisplayName = string.IsNullOrWhiteSpace(name) ? profileId switch
        {
            DefaultId => "默认环境",
            "prd" or "prod" => "生产环境",
            "dev" => "开发环境",
            "test" => "测试环境",
            "sit" => "集成环境",
            "uat" => "验收环境",
            _ => profileId.ToUpperInvariant()
        } : name.Trim();
        var configRoot = Path.Combine(baseDirectory, "Config");
        ConfigDirectory = IsDefault ? configRoot : Path.Combine(configRoot, profileId);
        OutputDirectory = Path.Combine(baseDirectory, "output", profileId);
        LogDirectory = Path.Combine(baseDirectory, "log", profileId);
        BackupDirectory = Path.Combine(baseDirectory, "backup", profileId);
        TempDirectory = Path.Combine(baseDirectory, "temp", profileId);
    }

    public string ProfileId { get; }
    internal static ProfileType InferType(string id) => id switch
    {
        "prd" or "prod" or "production" => ProfileType.PROD,
        "uat" => ProfileType.UAT,
        "sit" => ProfileType.SIT,
        "dev" => ProfileType.DEV,
        _ => ProfileType.TEST
    };
    public bool IsDefault => ProfileId == DefaultId;
    public string DisplayName { get; }
    public ProfileType Type { get; }
    public bool IsProduction => Type == ProfileType.PROD;
    internal string Caption => DisplayName.Equals(ProfileId, StringComparison.OrdinalIgnoreCase)
        ? DisplayName : $"{DisplayName}  {ProfileId.ToUpperInvariant()}";

    public string ConfigDirectory { get; }
    public string ConfigPath => Path.Combine(ConfigDirectory, "release.config");
    public string DatabaseConfigPath => Path.Combine(ConfigDirectory, "database.config");
    public string HealthConfigPath => Path.Combine(ConfigDirectory, "health.config");
    public string OutputDirectory { get; }
    public string LogDirectory { get; }
    public string BackupDirectory { get; }
    public string TempDirectory { get; }
    internal string ZipDirectory => Path.Combine(TempDirectory, "zip");
    internal string UnzipDirectory => Path.Combine(TempDirectory, "unzip");
    internal bool HasConfigFiles => File.Exists(ConfigPath) && File.Exists(DatabaseConfigPath);

    public ReleaseConfig LoadConfig()
    {
        // 配置缺失时不生成空文件，避免把错误的环境当成可用环境。
        return ReleaseConfig.Load(ConfigPath);
    }

    public void EnsureWorkFolders()
    {
        Directory.CreateDirectory(OutputDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(BackupDirectory);
        Directory.CreateDirectory(ZipDirectory);
        Directory.CreateDirectory(UnzipDirectory);
    }
}
