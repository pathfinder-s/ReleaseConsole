using static PlantUMESReleaseConsole.ConfigurationDisplay;

namespace PlantUMESReleaseConsole;

internal sealed partial class ConfigurationSheet
{
    private sealed record Field(string Name, string Value, string[]? Files = null);

    // 只保留展示数据，切换环境时整体替换。筛选和展开清单不再访问原始配置。
    private sealed class SheetValues
    {
        public string ConfigDirectory { get; }
        public string ServerSource { get; }
        public Field[] Database { get; }
        public string[][] Servers { get; }
        public Field[] Deployment { get; }
        public Field[] Timeouts { get; }
        public Field[] Directories { get; }
        public Field[] Build { get; }
        public Field[] Version { get; }

        public SheetValues(ReleaseConfig config, ReleaseWorkspace workspace)
        {
            ConfigDirectory = FilePath(workspace.ConfigDirectory);
            ServerSource = File.Exists(Path.Combine(workspace.ConfigDirectory, "release.local.config"))
                ? "已合并 release.local.config"
                : "release.config";
            var db = config.Database;
            var provider = Provider(db.Provider);
            Database =
            [
                new("数据库类型", provider),
                new("主机地址", Host(db.Host)),
                new("端口", db.Port.ToString()),
                new(provider == "Oracle" ? "服务名" : "数据库名", Identifier(db.Database)),
                new("程序名", Identifier(db.ProgramName))
            ];

            var remote = config.Remote;
            var servers = remote.EffectiveServers().Where(server => !string.IsNullOrWhiteSpace(server.Ssh.Host)).ToArray();
            Servers = servers.Select(server => new[]
            {
                Identifier(server.DisplayName),
                Host(server.Ssh.Host),
                server.Ssh.Port.ToString(),
                Identifier(server.ServiceName),
                FilePath(server.Server.BuildPath)
            }).ToArray();

            var paths = servers.Select(server => server.Server.BuildPath).Distinct().ToArray();
            var folder = paths.Length > 1 ? "各服务器部署目录" : paths.FirstOrDefault();
            var prefix = string.IsNullOrWhiteSpace(folder) ? null : folder.TrimEnd('/') + "/";
            Deployment =
            [
                new("前端压缩包", FilePath(prefix == null ? remote.UpdateFileName : $"{prefix}UpgradeFile/{remote.UpdateFileName}")),
                new("后端 JAR 目录", FilePath(prefix == null ? null : prefix + "ulib"))
            ];
            Timeouts =
            [
                new("停止等待", $"{remote.StopWaitSeconds} 秒"),
                new("启动等待", $"{remote.StartWaitSeconds} 秒"),
                new("连接超时", $"{remote.ConnectTimeoutSeconds} 秒"),
                new("操作超时", $"{remote.OperationTimeoutSeconds} 秒")
            ];
            Directories =
            [
                new("发布产物", FilePath(workspace.OutputDirectory)),
                new("执行日志", FilePath(workspace.LogDirectory)),
                new("发布备份", FilePath(workspace.BackupDirectory))
            ];

            var build = config.Build;
            Build =
            [
                new("工作目录", FilePath(config.WorkDir)),
                new("代码更新", Identifier(config.CodeUpdateTool?.ToUpperInvariant())),
                new("前端方案", FilePath(build.Frontend.SolutionPath)),
                new("前端输出", FilePath(build.Frontend.BuildOutputDir)),
                new("后端 POM", FilePath(build.Backend.PomPath)),
                new("后端输出", FilePath(build.Backend.BuildOutputDir)),
                new("MSBuild", FilePath(build.Env.Msbuild)),
                new("JDK", FilePath(build.Env.Jdk)),
                new("Maven", FilePath(build.Env.Mvn))
            ];
            var version = config.VersionUpdate;
            Version =
            [
                new("版本文件", FilePath(version.SearchFile)),
                new("版本前缀", Identifier(version.ReplacementPrefix)),
                new("匹配规则", VersionPattern(version.VersionRegex)),
                FileGroup("默认替换文件", build.Frontend.DefaultReplaceFiles),
                FileGroup("忽略模块", build.Frontend.IgnoreModules)
            ];
        }

        private static Field FileGroup(string title, List<string>? files)
        {
            var names = files?.Select(Identifier).ToArray() ?? [];
            return names.Length == 0 ? new Field(title, "无") : new Field(title, $"{names.Length} 项", names);
        }
    }
}
