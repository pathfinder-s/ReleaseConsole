using System;
using System.Data;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PlantUMESReleaseConsole;

public sealed class VersionUpdateService
{
    private readonly ReleaseConfig config;
    private readonly Action<string> log;

    public VersionUpdateService(ReleaseConfig config, Action<string> log)
    {
        this.config = config;
        this.log = log;
    }

    public string? CurrentVersion { get; private set; }
    public string? VersionFile { get; private set; }
    internal Action<ProgressItem>? ReportProgress { get; init; }

    public VersionInfo ReadCurrentVersion()
    {
        ReportProgress?.Invoke(new(1, "本地客户端", "读取版本文件"));
        var (file, fileVersion) = FindVersion();
        ReportProgress?.Invoke(new(1, "本地客户端", fileVersion, ProgressState.Passed));
        ReportProgress?.Invoke(new(2, "服务器 MES", "等待数据库返回版本"));
        var serverMesVersion = ReadServerMesVersion();
        ReportProgress?.Invoke(new(2, "服务器 MES", serverMesVersion.Length == 0 ? "未设置版本" : serverMesVersion, ProgressState.Passed));
        VersionFile = file;
        CurrentVersion = fileVersion;
        log($"本地客户端版本: {fileVersion}");
        log($"服务器 MES 版本: {serverMesVersion}");
        log($"版本文件: {file}");
        return new VersionInfo(fileVersion, serverMesVersion);
    }

    public VersionUpdateSnapshot UpdateVersion(string targetVersion)
    {
        var (file, oldVersion) = FindVersion();
        var replacement = NormalizeVersion(targetVersion);
        var text = File.ReadAllText(file, Encoding.UTF8);
        VersionFile = file;

        if (oldVersion == replacement)
        {
            CurrentVersion = replacement;
            log($"本地客户端版本已是目标版本: {replacement}");
            return new VersionUpdateSnapshot(file, text, false);
        }

        File.Copy(file, file + ".bak", true);

        var updated = ReplaceFirstMatch(text, config.VersionUpdate.VersionRegex, replacement);
        if (updated == text) throw new InvalidOperationException("版本号替换失败");
        File.WriteAllText(file, updated, Encoding.UTF8);
        CurrentVersion = replacement;
        log($"本地客户端版本已更新: {oldVersion} -> {replacement}");
        return new VersionUpdateSnapshot(file, text, true);
    }

    public void RestoreVersion(VersionUpdateSnapshot snapshot)
    {
        if (!snapshot.FileChanged) return;
        File.WriteAllText(snapshot.File, snapshot.OriginalText, Encoding.UTF8);
        log("编译失败，版本文件已恢复");
    }

    public void TestDatabase()
    {
        var version = ReadServerMesVersion();
        log($"数据库连接正常，当前服务器 MES 版本: {version}");
    }

    private string ReadServerMesVersion()
    {
        using (var connection = DatabaseConnectionFactory.Create(config.Database))
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                DatabaseConnectionFactory.BindByNameIfNeeded(command);
                var programNameMarker = DatabaseConnectionFactory.ParameterMarker(config.Database, "programName");
                command.CommandText = $"SELECT DATA_2 FROM MCTMDATAMAST WHERE FACTORY='CENTRAL' AND TABLE_NAME='UPGRADE_OPTION' AND KEY_1={programNameMarker}";
                DatabaseConnectionFactory.AddStringParameter(command, "programName", config.Database.ProgramName);
                var value = command.ExecuteScalar();
                var text = Convert.ToString(value);
                return text == null ? string.Empty : text.Trim();
            }
        }
    }

    public void UpdateServerMesVersionAfterDeploy(string version) => UpdateDeploymentVersion(version);

    internal (string Previous, string Current) UpdateDeploymentVersion(string version)
    {
        var replacement = NormalizeVersion(version);
        var oldVersion = ReadServerMesVersion();
        if (oldVersion == replacement)
        {
            log($"服务器 MES 版本已是目标版本: {replacement}");
            return (oldVersion, replacement);
        }
        UpdateServerMesVersion(replacement);
        log($"服务器 MES 版本已更新: {oldVersion} -> {replacement}");
        return (oldVersion, replacement);
    }

    private void UpdateServerMesVersion(string version)
    {
        using (var connection = DatabaseConnectionFactory.Create(config.Database))
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                DatabaseConnectionFactory.BindByNameIfNeeded(command);
                var versionMarker = DatabaseConnectionFactory.ParameterMarker(config.Database, "version");
                var programNameMarker = DatabaseConnectionFactory.ParameterMarker(config.Database, "programName");
                command.CommandText = $"UPDATE MCTMDATAMAST SET DATA_2={versionMarker} WHERE FACTORY='CENTRAL' AND TABLE_NAME='UPGRADE_OPTION' AND KEY_1={programNameMarker}";
                DatabaseConnectionFactory.AddStringParameter(command, "version", version);
                DatabaseConnectionFactory.AddStringParameter(command, "programName", config.Database.ProgramName);
                var rows = command.ExecuteNonQuery();
                if (rows <= 0) throw new InvalidOperationException("服务器 MES 版本更新失败，未更新任何记录");
            }
        }
    }

    private (string File, string Version) FindVersion()
    {
        var file = config.FullPath(config.VersionUpdate.SearchFile);
        if (!File.Exists(file)) throw new FileNotFoundException("找不到本地版本文件，请检查版本文件配置。", file);

        var text = File.ReadAllText(file, Encoding.UTF8);
        var match = Regex.Match(text, config.VersionUpdate.VersionRegex, RegexOptions.None, TimeSpan.FromSeconds(3));
        if (match.Success) return (file, match.Value);

        throw new InvalidOperationException("未找到版本号，请检查 versionRegex");
    }

    internal string NormalizeVersion(string version)
    {
        version = version.Trim();
        var prefix = config.VersionUpdate.ReplacementPrefix;
        if (!string.IsNullOrEmpty(prefix) && !version.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            version = prefix + version;
        }
        return version;
    }

    private static string ReplaceFirstMatch(string text, string pattern, string replacement)
    {
        var replaced = false;
        return Regex.Replace(text, pattern, match =>
        {
            if (replaced) return match.Value;
            replaced = true;
            return replacement;
        }, RegexOptions.None, TimeSpan.FromSeconds(3));
    }
}

public sealed class VersionInfo
{
    public VersionInfo(string localClientVersion, string serverMesVersion)
    {
        LocalClientVersion = localClientVersion;
        ServerMesVersion = serverMesVersion;
    }

    public string LocalClientVersion { get; private set; }
    public string ServerMesVersion { get; private set; }
}

public sealed class VersionUpdateSnapshot
{
    public VersionUpdateSnapshot(string file, string originalText, bool fileChanged)
    {
        File = file;
        OriginalText = originalText;
        FileChanged = fileChanged;
    }

    public string File { get; private set; }
    public string OriginalText { get; private set; }
    public bool FileChanged { get; private set; }
}
