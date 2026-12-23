using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Diagnostics;

namespace PlantUMESReleaseConsole;

public sealed class ReleaseConfig
{
    public string WorkDir { get; set; } = string.Empty;
    public string CodeUpdateTool { get; set; } = "svn";
    public VersionUpdateConfig VersionUpdate { get; set; } = new();
    public BuildConfig Build { get; set; } = new();
    public RemoteConfig Remote { get; set; } = new();
    [JsonIgnore]
    public LogExtractionConfig LogExtraction { get; set; } = new();

    [JsonIgnore]
    public DatabaseConfig Database { get; private set; } = new();

    [JsonIgnore]
    public string BaseDir => string.IsNullOrWhiteSpace(WorkDir) ? AppContext.BaseDirectory : WorkDir;

    public string FullPath(string path) => Path.IsPathFullyQualified(path) ? path : Path.Combine(BaseDir, path);

    public static ReleaseConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var createdConfig = new ReleaseConfig();
            Save(path, createdConfig);
            return createdConfig;
        }

        return Load(path, createDatabase: true);
    }

    internal static ReleaseConfig Load(string path, bool createDatabase = false)
    {
        var loadedConfig = LoadSingleConfig(path);
        var localOverridePath = LocalOverridePath(path);
        if (File.Exists(localOverridePath))
        {
            var localOverride = LoadSingleConfig(localOverridePath);
            MergeRemote(loadedConfig.Remote, localOverride.Remote);
        }
        var databasePath = DatabaseConfigPath(path);
        loadedConfig.Database = createDatabase
            ? DatabaseConfig.LoadOrCreate(databasePath)
            : DatabaseConfig.Load(databasePath);
        loadedConfig.LogExtraction ??= new LogExtractionConfig();
        loadedConfig.LogExtraction.ApplyDefaults();
        return loadedConfig;
    }

    public static void Save(string path, ReleaseConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions()));
    }

    private static string DatabaseConfigPath(string releaseConfigPath)
    {
        var configDir = Path.GetDirectoryName(Path.GetFullPath(releaseConfigPath)) ?? AppContext.BaseDirectory;
        return Path.Combine(configDir, "database.config");
    }

    private static string LocalOverridePath(string releaseConfigPath)
    {
        var configDir = Path.GetDirectoryName(Path.GetFullPath(releaseConfigPath)) ?? AppContext.BaseDirectory;
        return Path.Combine(configDir, "release.local.config");
    }

    private static ReleaseConfig LoadSingleConfig(string path)
    {
        var json = StripHashComments(File.ReadAllText(path));
        var config = JsonSerializer.Deserialize<ReleaseConfig>(json, JsonOptions())
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} 必须包含配置对象");
        // 省略的配置节由属性初始值补齐，显式 null 则不能用于合并或展示。
        if (config.Build?.Env == null || config.Build.Frontend == null || config.Build.Backend == null
            || config.VersionUpdate == null || config.Remote?.Ssh == null || config.Remote.Server == null
            || config.Remote.Servers == null || config.Remote.Servers.Any(server => server?.Ssh == null || server.Server == null))
            throw new InvalidDataException($"{Path.GetFileName(path)} 的构建、版本或服务器配置节不能为 null");
        return config;
    }

    private static void MergeRemote(RemoteConfig target, RemoteConfig source)
    {
        if (!string.IsNullOrWhiteSpace(source.UpdateFileName)) target.UpdateFileName = source.UpdateFileName;
        if (source.StopWaitSeconds > 0) target.StopWaitSeconds = source.StopWaitSeconds;
        if (source.StartWaitSeconds > 0) target.StartWaitSeconds = source.StartWaitSeconds;
        if (source.ConnectTimeoutSeconds > 0) target.ConnectTimeoutSeconds = source.ConnectTimeoutSeconds;
        if (source.OperationTimeoutSeconds > 0) target.OperationTimeoutSeconds = source.OperationTimeoutSeconds;

        if (!string.IsNullOrWhiteSpace(source.Ssh.Host)
            || !string.IsNullOrWhiteSpace(source.Ssh.Username)
            || !string.IsNullOrWhiteSpace(source.Ssh.Password))
        {
            target.Ssh = source.Ssh;
        }

        if (!string.IsNullOrWhiteSpace(source.Server.BuildPath))
        {
            target.Server = source.Server;
        }

        if (source.Servers.Count > 0)
        {
            target.Servers = source.Servers;
        }
    }

    public string ValidateForBuild(string targetVersion)
    {
        var errors = new List<string>();
        ValidateBase(errors);
        ValidateBuildEnv(errors);
        Database.Validate(errors);
        if (string.IsNullOrWhiteSpace(targetVersion)) errors.Add("目标版本号不能为空");
        if (!IsLocalAbsolutePath(Build.Frontend.SolutionPath) || !File.Exists(Build.Frontend.SolutionPath)) errors.Add("前端解决方案文件必须是存在的绝对路径");
        if (!IsLocalAbsolutePath(Build.Backend.PomPath) || !File.Exists(Build.Backend.PomPath)) errors.Add("后端 parent pom 必须是存在的绝对路径");
        if (!IsLocalAbsolutePath(VersionUpdate.SearchFile) || !File.Exists(VersionUpdate.SearchFile)) errors.Add("版本文件必须是存在的绝对路径");
        if (string.IsNullOrWhiteSpace(VersionUpdate.VersionRegex)) errors.Add("版本号正则未配置");
        return string.Join(Environment.NewLine, errors);
    }

    public string ValidateForGenerate()
    {
        var errors = new List<string>();
        ValidateBase(errors);
        if (!IsLocalAbsolutePath(Build.Frontend.BuildOutputDir)) errors.Add("前端编译后 DLL/EXE 路径必须是绝对路径");
        if (!IsLocalAbsolutePath(Build.Backend.BuildOutputDir)) errors.Add("后端 ulib 路径必须是绝对路径");
        ValidateSsh(errors);
        foreach (var server in Remote.EffectiveServers())
        {
            if (!IsRemoteAbsolutePath(server.Server.BuildPath)) errors.Add($"[{server.DisplayName}] 服务器 buildPath 必须是绝对路径");
        }
        return string.Join(Environment.NewLine, errors);
    }

    public string ValidateForDeploy()
    {
        var errors = new List<string>();
        ValidateBase(errors);
        ValidateSsh(errors);
        foreach (var server in Remote.EffectiveServers())
        {
            if (!IsRemoteAbsolutePath(server.Server.BuildPath)) errors.Add($"[{server.DisplayName}] 服务器 buildPath 必须是绝对路径");
        }
        return string.Join(Environment.NewLine, errors);
    }

    public string ValidateForSshTest()
    {
        var errors = new List<string>();
        ValidateBase(errors);
        ValidateSsh(errors);
        return string.Join(Environment.NewLine, errors);
    }

    public string ValidateForEnvironmentCheck()
    {
        var errors = new List<string>();
        ValidateBase(errors);
        ValidateBuildEnv(errors);
        return string.Join(Environment.NewLine, errors);
    }

    public string ValidateForLogExtraction()
    {
        var errors = new List<string>();
        ValidateBase(errors);
        ValidateSsh(errors);
        LogExtraction.ApplyDefaults();
        if (LogExtraction.MaxResultsPerServer <= 0) errors.Add("logExtraction.maxResultsPerServer 必须大于 0");
        if (string.IsNullOrWhiteSpace(LogExtraction.RemoteLogDirPattern)) errors.Add("logExtraction.remoteLogDirPattern 未配置");
        if (LogExtraction.FilePatterns.Count == 0) errors.Add("logExtraction.filePatterns 未配置");

        foreach (var server in Remote.EffectiveServers())
        {
            if (!IsRemoteAbsolutePath(server.Server.BuildPath)) errors.Add($"[{server.DisplayName}] 服务器 buildPath 必须是绝对路径");
        }
        return string.Join(Environment.NewLine, errors);
    }

    public string ValidateForConnectionTest()
    {
        var errors = new List<string>();
        ValidateBase(errors);
        Database.Validate(errors);
        ValidateSsh(errors);
        return string.Join(Environment.NewLine, errors);
    }

    private void ValidateBase(List<string> errors)
    {
        if (!IsLocalAbsolutePath(WorkDir) || !Directory.Exists(WorkDir)) errors.Add("工作目录必须是存在的绝对路径");
        if (!string.IsNullOrWhiteSpace(CodeUpdateTool)
            && !CodeUpdateTool.Equals("svn", StringComparison.OrdinalIgnoreCase)
            && !CodeUpdateTool.Equals("git", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("代码更新工具只能是 svn/git 或留空");
        }
    }

    private void ValidateBuildEnv(List<string> errors)
    {
        if (!IsConfiguredExecutable(Build.Env.Msbuild, "MSBuild.exe")) errors.Add("build.env.msbuild 必须配置为存在的 MSBuild.exe 文件或所在目录");
        if (!IsConfiguredJdkHome(Build.Env.Jdk)) errors.Add("build.env.jdk 必须配置为存在的 JDK 10+ 根目录或 javac.exe 路径");
        if (!IsConfiguredMaven(Build.Env.Mvn)) errors.Add("build.env.mvn 必须配置为存在的 Maven 根目录、bin 目录或 mvn 可执行文件路径");
    }

    private void ValidateSsh(List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(Remote.UpdateFileName)) errors.Add("remote.updateFileName 未配置");
        if (Remote.UpdateFileName.IndexOfAny(new[] { '/', '\\' }) >= 0) errors.Add("remote.updateFileName 只能是文件名，不能包含路径");
        if (Remote.StopWaitSeconds < 0) errors.Add("stopWaitSeconds 不能小于 0");
        if (Remote.StartWaitSeconds < 0) errors.Add("startWaitSeconds 不能小于 0");

        foreach (var server in Remote.EffectiveServers())
        {
            if (string.IsNullOrWhiteSpace(server.ServiceName)) errors.Add($"[{server.DisplayName}] 服务名 serviceName 未配置");
            if (string.IsNullOrWhiteSpace(server.Ssh.Host)) errors.Add($"[{server.DisplayName}] SSH Host 未配置");
            if (string.IsNullOrWhiteSpace(server.Ssh.Username)) errors.Add($"[{server.DisplayName}] SSH 用户名未配置");
            if (string.IsNullOrWhiteSpace(server.Ssh.Password)) errors.Add($"[{server.DisplayName}] SSH 密码未配置");
        }
    }

    private static bool IsLocalAbsolutePath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) && !path.StartsWith("/", StringComparison.Ordinal);
    }

    private static bool IsConfiguredExecutable(string configuredPath, string executableName)
    {
        if (!IsLocalAbsolutePath(configuredPath)) return false;
        var path = configuredPath.Trim().Trim('"');
        if (File.Exists(path)) return Path.GetFileName(path).Equals(executableName, StringComparison.OrdinalIgnoreCase);
        return Directory.Exists(path) && File.Exists(Path.Combine(path, executableName));
    }

    private static bool IsConfiguredJdkHome(string configuredJdk)
    {
        if (!IsLocalAbsolutePath(configuredJdk)) return false;
        var javaHome = NormalizeJdkHomePath(configuredJdk);
        return GetJdkMajorVersion(javaHome) >= 10;
    }

    private static bool IsConfiguredMaven(string configuredMaven)
    {
        if (!IsLocalAbsolutePath(configuredMaven)) return false;
        var path = configuredMaven.Trim().Trim('"');
        if (File.Exists(path)) return IsMavenExecutable(path);
        if (!Directory.Exists(path)) return false;
        var binDir = Path.GetFileName(path).Equals("bin", StringComparison.OrdinalIgnoreCase) ? path : Path.Combine(path, "bin");
        return new[] { "mvn.cmd", "mvn.bat", "mvn.exe" }.Any(fileName => File.Exists(Path.Combine(binDir, fileName)));
    }

    private static bool IsMavenExecutable(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("mvn.cmd", StringComparison.OrdinalIgnoreCase)
            || name.Equals("mvn.bat", StringComparison.OrdinalIgnoreCase)
            || name.Equals("mvn.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeJdkHomePath(string path)
    {
        var javaHome = path.Trim().Trim('"');
        if (File.Exists(javaHome)) javaHome = Path.GetDirectoryName(Path.GetDirectoryName(javaHome)!)!;
        if (Path.GetFileName(javaHome).Equals("bin", StringComparison.OrdinalIgnoreCase)) javaHome = Path.GetDirectoryName(javaHome)!;
        return javaHome;
    }

    private static int GetJdkMajorVersion(string javaHome)
    {
        if (string.IsNullOrWhiteSpace(javaHome)) return 0;
        var javac = Path.Combine(javaHome, "bin", "javac.exe");
        if (!File.Exists(javac)) return 0;
        var version = FileVersionInfo.GetVersionInfo(javac).ProductVersion ?? string.Empty;
        var match = Regex.Match(version, @"^(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) ? major : 0;
    }

    private static bool IsRemoteAbsolutePath(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && path.StartsWith("/", StringComparison.Ordinal);
    }

    public static string StripHashCommentsForConfig(string text) => StripHashComments(text);

    private static string StripHashComments(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = StripLineComment(lines[i]);
        }
        return string.Join('\n', lines);
    }

    private static string StripLineComment(string line)
    {
        var inString = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\')) inString = !inString;
            if (c == '#' && !inString) return line[..i];
        }
        return line;
    }

    private static JsonSerializerOptions JsonOptions()
    {
        return new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
        };
    }
}

public sealed class VersionUpdateConfig
{
    public string SearchFile { get; set; } = string.Empty;
    public string VersionRegex { get; set; } = string.Empty;
    public string ReplacementPrefix { get; set; } = string.Empty;
}

public sealed class BuildConfig
{
    public BuildEnvConfig Env { get; set; } = new();
    public FrontendBuildConfig Frontend { get; set; } = new();
    public BackendBuildConfig Backend { get; set; } = new();
}

public sealed class BuildEnvConfig
{
    public string Msbuild { get; set; } = string.Empty;
    public string Jdk { get; set; } = string.Empty;
    public string Mvn { get; set; } = string.Empty;
}

public sealed class FrontendBuildConfig
{
    public string SolutionPath { get; set; } = string.Empty;
    public string BuildOutputDir { get; set; } = string.Empty;
    public List<string> DefaultReplaceFiles { get; set; } = new();
    public List<string> IgnoreModules { get; set; } = new();
}

public sealed class BackendBuildConfig
{
    public string PomPath { get; set; } = string.Empty;
    public string BuildOutputDir { get; set; } = string.Empty;
}

public sealed class RemoteConfig
{
    public string UpdateFileName { get; set; } = "PlantUMesClient.ZIP";
    public int StopWaitSeconds { get; set; } = 20;
    public int StartWaitSeconds { get; set; } = 60;
    public int ConnectTimeoutSeconds { get; set; } = 30;
    public int OperationTimeoutSeconds { get; set; } = 300;
    public SshConfig Ssh { get; set; } = new();
    public ServerConfig Server { get; set; } = new();
    public List<RemoteServerConfig> Servers { get; set; } = new();

    public IReadOnlyList<RemoteServerConfig> EffectiveServers()
    {
        if (Servers.Count > 0) return Servers;
        return new[] { new RemoteServerConfig { Name = "default", Ssh = Ssh, Server = Server } };
    }
}

public sealed class RemoteServerConfig
{
    public string Name { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public SshConfig Ssh { get; set; } = new();
    public ServerConfig Server { get; set; } = new();

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Ssh.Host : Name;
}

public sealed class SshConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool SecondPwdCheck { get; set; }
}

public sealed class LogExtractionConfig
{
    public string RemoteLogDirPattern { get; set; } = "{serverBuildPath}/log";
    public List<string> FilePatterns { get; set; } = new List<string> { "meslog.log", "meslog-*.log" };
    public string RidRegex { get; set; } = @"RID=\[([^\]]+)\]";
    public int MaxResultsPerServer { get; set; } = 100;
    public int DefaultHours { get; set; } = 3;

    public void ApplyDefaults()
    {
        if (string.IsNullOrWhiteSpace(RemoteLogDirPattern)) RemoteLogDirPattern = "{serverBuildPath}/log";
        if (FilePatterns == null || FilePatterns.Count == 0) FilePatterns = new List<string> { "meslog.log", "meslog-*.log" };
        if (string.IsNullOrWhiteSpace(RidRegex)) RidRegex = @"RID=\[([^\]]+)\]";
        if (MaxResultsPerServer <= 0) MaxResultsPerServer = 100;
        if (MaxResultsPerServer > LogSearchRequest.MaxAllowedResultsPerServer) MaxResultsPerServer = LogSearchRequest.MaxAllowedResultsPerServer;
        if (DefaultHours <= 0) DefaultHours = 3;
        if (DefaultHours > 24) DefaultHours = 24;
    }

    public string RemoteLogDir(ServerConfig server)
    {
        ApplyDefaults();
        return RemoteLogDirPattern
            .Replace("{serverBuildPath}", server.BuildPath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            .TrimEnd('/');
    }
}

public sealed class ServerConfig
{
    public string BuildPath { get; set; } = string.Empty;
}

public sealed class DatabaseConfig
{
    public string Provider { get; set; } = "oracle";
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 1521;
    public string Database { get; set; } = string.Empty;
    public string ProgramName { get; set; } = "MESClient";
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    [JsonIgnore]
    public string LegacyProgramName { get; private set; } = string.Empty;

    [JsonIgnore]
    public string LegacyOracleUrl { get; private set; } = string.Empty;

    public static DatabaseConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var config = new DatabaseConfig();
            Save(path, config);
            return config;
        }

        return Load(path);
    }

    internal static DatabaseConfig Load(string path)
    {
        var json = ReleaseConfig.StripHashCommentsForConfig(File.ReadAllText(path));
        var loadedConfig = JsonSerializer.Deserialize<DatabaseConfig>(json, JsonOptions())
            ?? throw new InvalidDataException("database.config 必须包含配置对象");
        loadedConfig.LoadLegacyFields(json);
        loadedConfig.ApplyLegacyOracleUrl();
        return loadedConfig;
    }

    public static void Save(string path, DatabaseConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions()));
    }

    public void Validate(List<string> errors)
    {
        ApplyLegacyOracleUrl();
        var provider = DatabaseConnectionFactory.NormalizeProvider(Provider);
        if (provider is not ("oracle" or "mysql" or "sqlserver" or "vastbase")) errors.Add($"数据库 provider 不支持: {Provider}");
        if (string.IsNullOrWhiteSpace(Host)) errors.Add("数据库 host 未配置");
        if (Port <= 0 || Port > 65535) errors.Add("数据库 port 必须在 1 到 65535 之间");
        if (string.IsNullOrWhiteSpace(Database)) errors.Add("数据库 database 未配置");
        if (string.IsNullOrWhiteSpace(ProgramName)) errors.Add("数据库 programName 未配置");
        if (string.IsNullOrWhiteSpace(Username)) errors.Add("数据库 username 未配置");
        if (string.IsNullOrWhiteSpace(Password)) errors.Add("数据库 password 未配置");
    }

    private void LoadLegacyFields(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        if (document.RootElement.TryGetProperty("oracleUrl", out var oracleUrl)
            && oracleUrl.ValueKind == JsonValueKind.String)
        {
            LegacyOracleUrl = oracleUrl.GetString() ?? string.Empty;
        }

        if (document.RootElement.TryGetProperty("programName", out var programName)
            && programName.ValueKind == JsonValueKind.String)
        {
            LegacyProgramName = programName.GetString() ?? string.Empty;
        }
    }

    internal void ApplyLegacyOracleUrl()
    {
        if (!string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(LegacyOracleUrl)) return;

        var text = LegacyOracleUrl.Trim();
        var jdbcMatch = Regex.Match(text, @"^jdbc:oracle:thin:@(?://)?(?<source>.+)$", RegexOptions.IgnoreCase);
        var source = jdbcMatch.Success
            ? jdbcMatch.Groups["source"].Value
            : Regex.Match(text, @"^(?://)?(?<source>[^\s]+:\d+/.+)$", RegexOptions.IgnoreCase).Groups["source"].Value;
        var match = Regex.Match(source, @"^(?<host>[^:/\s]+):(?<port>\d+)/(?<database>.+)$", RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups["port"].Value, out var port))
        {
            throw new InvalidOperationException("数据库 oracleUrl 格式不正确，请使用 //host:port/service 或 jdbc:oracle:thin:@//host:port/service");
        }

        Provider = "oracle";
        Host = match.Groups["host"].Value;
        Port = port;
        Database = match.Groups["database"].Value;
    }

    private static JsonSerializerOptions JsonOptions()
    {
        return new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
        };
    }
}
