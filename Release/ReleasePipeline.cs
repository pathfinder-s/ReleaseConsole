using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Oracle.ManagedDataAccess.Client;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace PlantUMESReleaseConsole;

public sealed class ReleasePipeline
{
    private readonly ReleaseConfig config;
    private readonly Action<string> log;
    private readonly Action<string> detailLog;
    private readonly Action<string> frontendBuildLog;
    private readonly Action<string> backendBuildLog;
    private readonly CommandRunner _runner;
    private readonly ReleaseWorkspace _workspace;
    private readonly List<string> _preparedBackendJars = new List<string>();
    private bool _cleanupWarningReported;

    public ReleasePipeline(
        ReleaseConfig config,
        Action<string> log,
        Action<string>? frontendBuildLog = null,
        Action<string>? backendBuildLog = null,
        ReleaseWorkspace? workspace = null,
        Action<string>? detailLog = null)
    {
        this.config = config;
        this.log = log;
        this.detailLog = detailLog ?? log;
        this.frontendBuildLog = frontendBuildLog ?? log;
        this.backendBuildLog = backendBuildLog ?? log;
        _workspace = workspace ?? new ReleaseProfileStore(AppContext.BaseDirectory).DefaultWorkspace;
        _runner = new CommandRunner(this.detailLog);
    }

    public string? PreparedFrontendZip { get; private set; }
    public string? PreparedBackupDirectory { get; private set; }
    public string? TargetVersion { get; private set; }
    public Action<int, int, string>? DeploymentProgress { get; set; }
    internal Action<ProgressItem>? ReportProgress { get; set; }
    public Func<int, CancellationToken, Task>? BeforeNextServerAsync { get; set; }
    public Func<IReadOnlyList<FrontendReplaceCandidate>, IReadOnlyList<BackendJarCandidate>, ReleaseFileSelectionResult?>? SelectReleaseFiles { get; set; }
    public IReadOnlyList<string> PreparedBackendJars { get { return _preparedBackendJars; } }

    public async Task<LogSearchResult> SearchLogsAsync(LogSearchRequest request, CancellationToken token)
    {
        var errors = config.ValidateForLogExtraction();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);
        var service = new LogExtractionService(config, SshCommandResultQuietAsync, log);
        return await service.SearchAsync(request, token);
    }

    public async Task<RidLogExtractionBatch> ExtractRidLogsAsync(IReadOnlyList<LogSearchHit> selectedHits, DateTime startTime, DateTime endTime, CancellationToken token)
    {
        var errors = config.ValidateForLogExtraction();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);
        var service = new LogExtractionService(config, SshCommandResultQuietAsync, log);
        return await service.ExtractRidAsync(selectedHits, startTime, endTime, token);
    }

    public void SetTargetVersion(string targetVersion)
    {
        if (!string.IsNullOrWhiteSpace(targetVersion)) TargetVersion = targetVersion;
    }

    public async Task BuildAsync(string targetVersion, CancellationToken token)
    {
        var errors = config.ValidateForBuild(targetVersion);
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);

        await RunBuildStepsAsync(targetVersion, UpdateCodeAsync, BuildFrontendAsync, PackageBackendAsync, token);
    }

    internal async Task RunBuildStepsAsync(string targetVersion, Func<CancellationToken, Task> updateCode,
        Func<CancellationToken, Task> buildFrontend, Func<CancellationToken, Task> packageBackend, CancellationToken token)
    {
        TargetVersion = targetVersion;
        detailLog("开始编译打包");
        if (string.IsNullOrWhiteSpace(config.CodeUpdateTool))
        {
            detailLog("代码更新已跳过");
            ReportProgress?.Invoke(new(1, "代码更新", "已跳过", ProgressState.Skipped));
        }
        else
        {
            await RunBuildStepAsync(new(1, "代码更新"), updateCode, token);
        }

        var version = new ProgressItem(2, "版本替换");
        ReportProgress?.Invoke(version);
        var versions = new VersionUpdateService(config, log);
        var versionSnapshot = versions.UpdateVersion(targetVersion);
        ReportProgress?.Invoke(version with { State = ProgressState.Passed });
        try
        {
            log("前端和后端开始并行编译");
            var frontendTask = RunBuildStepAsync(new(3, "前端编译"), buildFrontend, token);
            var backendTask = RunBuildStepAsync(new(4, "后端打包"), packageBackend, token);
            await Task.WhenAll(frontendTask, backendTask);
            detailLog("编译打包完成");
        }
        catch
        {
            if (versionSnapshot.FileChanged)
            {
                ReportProgress?.Invoke(version with { Message = "正在恢复原版本" });
                versions.RestoreVersion(versionSnapshot);
                ReportProgress?.Invoke(version with { Message = "已恢复原版本", State = ProgressState.Restored });
            }
            throw;
        }
    }

    // 每个分支自行报告结果，避免 Task.WhenAll 结束时只显示其中一个分支的异常。
    private async Task RunBuildStepAsync(ProgressItem step, Func<CancellationToken, Task> run, CancellationToken token)
    {
        ReportProgress?.Invoke(step);
        try
        {
            await run(token);
            ReportProgress?.Invoke(step with { State = ProgressState.Passed });
        }
        catch (OperationCanceledException)
        {
            ReportProgress?.Invoke(step with { Message = "已停止", State = ProgressState.Stopped });
            throw;
        }
        catch (Exception ex)
        {
            ReportProgress?.Invoke(step with { Message = ex.Message, State = ProgressState.Failed });
            throw;
        }
    }

    public async Task GenerateAsync(CancellationToken token)
    {
        await GenerateAsync(ExtraReleaseFiles.Empty, token);
    }

    public async Task GenerateAsync(ExtraReleaseFiles extraFiles, CancellationToken token)
    {
        PreparedFrontendZip = null;
        PreparedBackupDirectory = null;
        _cleanupWarningReported = false;
        _preparedBackendJars.Clear();
        var errors = config.ValidateForGenerate();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);
        extraFiles ??= ExtraReleaseFiles.Empty;

        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        detailLog($"开始替换生成，本次批次: {timestamp}");
        var zipDir = _workspace.ZipDirectory;
        var unzipRootDir = _workspace.UnzipDirectory;
        ClearDirectory(zipDir);
        ClearDirectory(unzipRootDir);
        detailLog("临时目录已清理");

        try
        {
            var sourceServer = config.Remote.EffectiveServers()[0];
            ReportProgress?.Invoke(new(1, "旧包备份"));
            detailLog($"正在备份 {sourceServer.DisplayName} 的发布文件");
            var backupRoot = Path.Combine(_workspace.BackupDirectory, timestamp);
            var clientBackupDir = Path.Combine(backupRoot, "client");
            var serverBackupDir = Path.Combine(backupRoot, "server");
            Directory.CreateDirectory(clientBackupDir);
            Directory.CreateDirectory(serverBackupDir);
            detailLog($"备份目录已创建: {backupRoot}");

            var sourceFrontendZipPath = FrontendZipPath(sourceServer.Server);
            var backupZip = Path.Combine(clientBackupDir, Path.GetFileName(sourceFrontendZipPath));
            IReadOnlyList<string> serverJarBackups;
            using (var scpDownloadClient = CreateReusableScpClient(sourceServer))
            {
                await ScpDownloadAsync(sourceServer, scpDownloadClient, sourceFrontendZipPath, backupZip, token, $"[{sourceServer.DisplayName}] 服务器 ZIP 下载失败");
                serverJarBackups = await BackupServerJarsAsync(sourceServer, scpDownloadClient, serverBackupDir, token);
            }
            detailLog($"[{sourceServer.DisplayName}] 共享 SCP 下载连接已关闭");
            detailLog($"服务器文件备份完成: ZIP 1 个，JAR {serverJarBackups.Count} 个");
            ReportProgress?.Invoke(new(1, "旧包备份", State: ProgressState.Passed));

            ReportProgress?.Invoke(new(2, "文件选择"));
            var downloadedZip = Path.Combine(zipDir, Path.GetFileName(sourceFrontendZipPath));
            File.Copy(backupZip, downloadedZip, true);

            var workExtractDir = Path.Combine(unzipRootDir, "client");
            Directory.CreateDirectory(workExtractDir);
            ZipFile.ExtractToDirectory(downloadedZip, workExtractDir, overwriteFiles: true);
            detailLog("ZIP 解压完成");

            var clientCandidates = GetFrontendReplaceCandidates();
            var serverCandidates = GetBackendJarCandidates();
            detailLog($"Client 候选文件 {clientCandidates.Count} 个，Server JAR 候选 {serverCandidates.Count} 个");
            if (SelectReleaseFiles != null) ReportProgress?.Invoke(new(2, "文件选择", State: ProgressState.Paused));
            var selection = SelectReleaseFiles == null
                ? new ReleaseFileSelectionResult(
                    clientCandidates.Where(candidate => candidate.Selected).Select(candidate => candidate.SourcePath).ToList(),
                    serverCandidates.Where(candidate => candidate.Selected).Select(candidate => candidate.SourcePath).ToList())
                : SelectReleaseFiles(clientCandidates, serverCandidates);
            if (selection == null) throw new OperationCanceledException();
            if (selection.ClientFiles.Count == 0) throw new InvalidOperationException("未选择任何 Client 文件");
            if (selection.ServerJars.Count == 0) throw new InvalidOperationException("未选择任何 Server JAR");
            detailLog($"已选择 Client 文件 {selection.ClientFiles.Count} 个，Server JAR {selection.ServerJars.Count} 个");
            ReportProgress?.Invoke(new(2, "文件选择", State: ProgressState.Passed));

            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                ReportProgress?.Invoke(new(3, "前端处理"));
                var replaceResult = ReplaceFrontendFiles(workExtractDir, selection.ClientFiles)
                    .Add(ReplaceFrontendFiles(workExtractDir, extraFiles.FrontendFiles));
                var packageDir = Path.Combine(_workspace.OutputDirectory, timestamp);
                var clientPackageDir = Path.Combine(packageDir, "client");
                var serverPackageDir = Path.Combine(packageDir, "server");
                Directory.CreateDirectory(clientPackageDir);
                Directory.CreateDirectory(serverPackageDir);
                detailLog($"输出目录已创建: {packageDir}");

                var frontendZip = Path.Combine(clientPackageDir, Path.GetFileName(sourceFrontendZipPath));
                if (File.Exists(frontendZip)) TryDeleteFile(frontendZip);
                ZipFile.CreateFromDirectory(workExtractDir, frontendZip, CompressionLevel.Fastest, false);
                detailLog($"前端 ZIP 已生成: {frontendZip}");
                detailLog($"前端：替换 {replaceResult.ReplacedCount}，新增 {replaceResult.AddedCount}");
                ReportProgress?.Invoke(new(3, "前端处理", State: ProgressState.Passed));

                ReportProgress?.Invoke(new(4, "后端处理"));
                AddPreparedBackendJars(CopySelectedJars(selection.ServerJars, serverPackageDir));
                AddPreparedBackendJars(CopySelectedJars(extraFiles.BackendJars, serverPackageDir));
                PreparedFrontendZip = frontendZip;
                PreparedBackupDirectory = backupRoot;
                detailLog($"后端：准备 {_preparedBackendJars.Count}");
                detailLog($"替换生成完成，发版预备文件目录: {packageDir}");
                detailLog($"本次服务器旧文件备份目录: {backupRoot}");
                detailLog($"生成完成，前端替换 {replaceResult.ReplacedCount} 个、新增 {replaceResult.AddedCount} 个，后端 {_preparedBackendJars.Count} 个 JAR");
                ReportProgress?.Invoke(new(4, "后端处理", State: ProgressState.Passed));
            }, token);
        }
        finally
        {
            try
            {
                await Task.Run(() =>
                {
                    ClearDirectory(zipDir);
                    ClearDirectory(unzipRootDir);
                }, CancellationToken.None);
                detailLog("临时目录已清理");
            }
            catch (Exception ex)
            {
                ReportCleanupWarning($"临时目录清理跳过: {ex.Message}");
            }
        }
    }

    public async Task DeployAsync(CancellationToken token)
    {
        var preparedFrontendZip = PreparedFrontendZip;
        if (string.IsNullOrWhiteSpace(preparedFrontendZip) || !File.Exists(preparedFrontendZip))
            throw new InvalidOperationException("前端 ZIP 未准备好");
        if (_preparedBackendJars.Count == 0 || _preparedBackendJars.Any(jar => !File.Exists(jar)))
            throw new InvalidOperationException("后端 JAR 未准备好");

        var errors = config.ValidateForDeploy();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);
        var targetVersion = TargetVersion;
        if (string.IsNullOrWhiteSpace(targetVersion)) throw new InvalidOperationException("目标版本缺失，请重新执行编译打包");

        var servers = config.Remote.EffectiveServers();
        detailLog($"开始执行发版，服务器数量: {servers.Count}");
        detailLog($"本次上传前端 ZIP: {preparedFrontendZip}");
        detailLog($"本次上传后端 JAR 数量: {_preparedBackendJars.Count}");

        await DeployServersAsync(servers, (server, index, ct) => DeployToServerAsync(server, index, preparedFrontendZip, ct), token);
        ReportProgress?.Invoke(new(servers.Count + 1, "MES 版本", "等待数据库确认"));
        // 所有服务均恢复后再写入版本。同步数据库调用放到后台，避免阻塞进度显示。
        var versions = await Task.Run(() => new VersionUpdateService(config, detailLog).UpdateDeploymentVersion(targetVersion));
        var result = versions.Previous == versions.Current ? $"{versions.Current} · 已是目标版本"
            : $"{(versions.Previous.Length == 0 ? "未设置" : versions.Previous)} → {versions.Current} · 已更新";
        ReportProgress?.Invoke(new(servers.Count + 1, "MES 版本", result, ProgressState.Passed));
        DeploymentProgress?.Invoke(servers.Count, servers.Count, string.Empty);
        detailLog("执行发版完成");
    }

    private async Task DeployServersAsync(
        IReadOnlyList<RemoteServerConfig> servers,
        Func<RemoteServerConfig, int, CancellationToken, Task> deploy,
        CancellationToken token)
    {
        for (var index = 0; index < servers.Count; index++)
        {
            // 只在一台服务恢复并验证通过后等待，避免在替换文件时暂停。
            if (index > 0 && BeforeNextServerAsync is { } beforeNextServer)
            {
                await beforeNextServer(index, token);
                token.ThrowIfCancellationRequested();
            }
            var remote = servers[index];
            DeploymentProgress?.Invoke(index, servers.Count, remote.DisplayName);
            var position = index + 1;
            ReportProgress?.Invoke(new(position, remote.DisplayName, $"正在停止 {remote.ServiceName}"));
            await deploy(remote, position, token);
            ReportProgress?.Invoke(new(position, remote.DisplayName, "已部署 · 服务验证通过", ProgressState.Passed));
        }
    }

    private async Task DeployToServerAsync(RemoteServerConfig remote, int index, string preparedFrontendZip, CancellationToken token)
    {
        void Report(string message) => ReportProgress?.Invoke(new(index, remote.DisplayName, message));

        detailLog($"[{remote.DisplayName}] 开始部署");
        detailLog($"[{remote.DisplayName}] 停止服务: {remote.ServiceName}");
        await ServiceControlCommandAsync(remote, "stop", token, $"[{remote.DisplayName}] 远程停止服务失败");
        Report("等待服务停止");
        if (config.Remote.StopWaitSeconds > 0)
        {
            detailLog($"[{remote.DisplayName}] 等待服务停止: {config.Remote.StopWaitSeconds} 秒");
            await Task.Delay(TimeSpan.FromSeconds(config.Remote.StopWaitSeconds), token);
        }
        await EnsureServiceStoppedAsync(remote, token);

        var remoteFrontendZipPath = FrontendZipPath(remote.Server);
        var remoteBackendJarDir = BackendJarDir(remote.Server);
        using (var scpUploadClient = CreateReusableScpClient(remote))
        {
            Report($"已停服 · 正在上传 {Path.GetFileName(preparedFrontendZip)}");
            await ScpUploadAsync(remote, scpUploadClient, preparedFrontendZip, remoteFrontendZipPath, token);
            for (var i = 0; i < _preparedBackendJars.Count; i++)
            {
                var jar = _preparedBackendJars[i];
                Report($"已停服 · 正在上传 JAR {i + 1}/{_preparedBackendJars.Count}　{Path.GetFileName(jar)}");
                var remoteJarPath = CombineRemote(remoteBackendJarDir, Path.GetFileName(jar));
                await ScpUploadAsync(remote, scpUploadClient, jar, remoteJarPath, token);
            }
        }
        detailLog($"[{remote.DisplayName}] 共享 SCP 上传连接已关闭");

        Report($"文件已上传 · 正在启动 {remote.ServiceName}");
        detailLog($"[{remote.DisplayName}] 启动服务: {remote.ServiceName}");
        await ServiceControlCommandAsync(remote, "start", token, $"[{remote.DisplayName}] 远程启动服务失败");
        if (config.Remote.StartWaitSeconds > 0) Report("等待服务启动稳定");
        await WaitForServiceStartAsync(remote, token);
        Report($"正在验证 {remote.ServiceName} 运行状态");
        await EnsureServiceActiveAsync(remote, token);
        detailLog($"[{remote.DisplayName}] 部署完成，服务已确认 active");
    }

    private async Task EnsureServiceStoppedAsync(RemoteServerConfig remote, CancellationToken token)
    {
        var result = await SshCommandResultAsync(remote, SystemctlCommand(remote, "is-active"), token);
        var status = NormalizeSystemctlStatus(result.Output);
        if (result.ExitCode == 0 || status == "active" || status == "activating")
        {
            throw new InvalidOperationException($"[{remote.DisplayName}] 服务未停止，当前状态: {status}");
        }
        detailLog($"[{remote.DisplayName}] 服务已停止，当前状态: {status}");
    }

    private async Task WaitForServiceStartAsync(RemoteServerConfig remote, CancellationToken token)
    {
        if (config.Remote.StartWaitSeconds <= 0) return;
        detailLog($"[{remote.DisplayName}] 等待服务启动稳定: {config.Remote.StartWaitSeconds} 秒");
        await Task.Delay(TimeSpan.FromSeconds(config.Remote.StartWaitSeconds), token);
    }

    private async Task EnsureServiceActiveAsync(RemoteServerConfig remote, CancellationToken token)
    {
        var result = await SshCommandResultAsync(remote, SystemctlCommand(remote, "is-active"), token);
        var status = NormalizeSystemctlStatus(result.Output);
        detailLog($"[{remote.DisplayName}] 服务运行状态: {status}");
        if (result.ExitCode != 0 || status != "active")
        {
            await SshCommandResultAsync(remote, SystemctlCommand(remote, "status"), token);
            throw new InvalidOperationException($"[{remote.DisplayName}] 服务未正常运行，当前状态: {status}");
        }
        await SshCommandAsync(remote, SystemctlCommand(remote, "status"), token, $"[{remote.DisplayName}] 服务状态检查失败");
    }

    private static string NormalizeSystemctlStatus(string output)
    {
        return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? string.Empty;
    }

    private static string SystemctlCommand(RemoteServerConfig remote, string action)
    {
        return $"systemctl {action} {QuoteShellArg(remote.ServiceName)}";
    }

    private static bool ShouldUseSecondPasswordCheck(RemoteServerConfig remote, string action)
    {
        return remote.Ssh.SecondPwdCheck
            && (action.Equals("start", StringComparison.OrdinalIgnoreCase)
                || action.Equals("stop", StringComparison.OrdinalIgnoreCase));
    }

    private static int CountSecondPasswordPrompts(string output)
    {
        if (string.IsNullOrEmpty(output)) return 0;
        return Regex.Matches(output, @"(?im)(?:Password\s*:|密码\s*[:：])").Count;
    }

    private static int ParseSecondPasswordExitCode(string output)
    {
        var matches = Regex.Matches(output ?? string.Empty, @"__PLANTUMES_EXIT__=(-?\d+)");
        return matches.Count > 0 && int.TryParse(matches[^1].Groups[1].Value, out var exitCode)
            ? exitCode
            : -1;
    }

    private static string BuildSecondPasswordCommand(string command)
    {
        return $"{command}; __plantumes_exit=$?; printf '\\n__PLANTUMES_EXIT__=%s\\n' \"$__plantumes_exit\"";
    }

    private static string RedactSecondPassword(string output, string password)
    {
        return string.IsNullOrEmpty(password)
            ? output
            : output.Replace(password, "******", StringComparison.Ordinal);
    }

    private static string QuoteShellArg(string value)
    {
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private async Task UpdateCodeAsync(CancellationToken token)
    {
        var updateTool = config.CodeUpdateTool.Trim().ToLowerInvariant();
        log("正在更新代码");
        if (updateTool == "svn")
        {
            await RunRequiredAsync("svn", "update", config.WorkDir, token, "SVN 更新失败，请确认 svn 已安装并配置 PATH");
            return;
        }
        await RunRequiredAsync("git", "pull", config.WorkDir, token, "Git 更新失败，请确认 git 已安装并配置 PATH");
    }

    private IReadOnlyList<FrontendReplaceCandidate> GetFrontendReplaceCandidates()
    {
        var buildDir = config.FullPath(config.Build.Frontend.BuildOutputDir);
        if (!Directory.Exists(buildDir)) throw new DirectoryNotFoundException($"前端编译输出目录不存在: {buildDir}");

        var defaultFiles = new HashSet<string>(
            config.Build.Frontend.DefaultReplaceFiles
                .Where(file => !string.IsNullOrWhiteSpace(file))
                .Select(file => Path.GetFileName(file.Trim())),
            StringComparer.OrdinalIgnoreCase);

        var files = Directory.EnumerateFiles(buildDir, "*.exe", SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(buildDir, "*.dll", SearchOption.TopDirectoryOnly))
            .OrderBy(path => Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(Path.GetFileName)
            .ToList();
        if (files.Count == 0) throw new FileNotFoundException($"前端编译输出目录未找到 DLL 或 EXE: {buildDir}");

        return files.Select(file => new FrontendReplaceCandidate(
            file,
            Path.GetFileName(file),
            File.GetLastWriteTime(file),
            defaultFiles.Contains(Path.GetFileName(file)))).ToList();
    }

    private FrontendReplaceResult ReplaceFrontendFiles(string extractDir, IReadOnlyList<string> selectedFiles)
    {
        var filesInZip = Directory.EnumerateFiles(extractDir, "*", SearchOption.AllDirectories)
            .GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key!, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var replacements = new List<(string Source, string Target, bool IsNew)>();
        foreach (var source in selectedFiles)
        {
            var fileName = Path.GetFileName(source);
            if (!filesInZip.TryGetValue(fileName, out var target))
            {
                target = Path.Combine(extractDir, fileName);
                replacements.Add((source, target, true));
                continue;
            }
            replacements.Add((source, target, false));
        }

        foreach (var replacement in replacements)
        {
            File.Copy(replacement.Source, replacement.Target, true);
        }
        return new FrontendReplaceResult(
            replacements.Count(replacement => !replacement.IsNew),
            replacements.Count(replacement => replacement.IsNew));
    }

    public async Task CheckEnvironmentAsync(CancellationToken token)
    {
        var errors = config.ValidateForEnvironmentCheck();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);

        ReportProgress?.Invoke(new(1, "MSBuild", "检查构建工具"));
        var msbuild = FindMsBuild(config.Build.Env.Msbuild);
        detailLog($"MSBuild: {msbuild}");
        await RunRequiredAsync(msbuild, "-version", config.WorkDir, token, "MSBuild 检查失败");
        ReportProgress?.Invoke(new(1, "MSBuild", "可用", ProgressState.Passed));

        ReportProgress?.Invoke(new(2, "JDK", "检查后端构建环境"));
        var javaHome = ResolveConfiguredJdkHome(config.Build.Env.Jdk);
        var environment = CreateBackendEnvironmentVariables(javaHome);
        detailLog($"JDK: {javaHome}");
        var javac = await _runner.RunAsync(Path.Combine(javaHome, "bin", "javac.exe"), "-version", config.WorkDir, token, environment: environment);
        if (!javac.Success || !IsJavac10OrLater(javac.Output)) throw new InvalidOperationException("JDK 10+ 检查失败，请配置 build.env.jdk 指向 JDK 10 根目录");

        ReportProgress?.Invoke(new(2, "JDK", "符合 Java 10+ 要求", ProgressState.Passed));
        ReportProgress?.Invoke(new(3, "Maven", "读取 Maven 版本"));
        var mavenExe = ResolveConfiguredMaven(config.Build.Env.Mvn);
        detailLog($"Maven: {mavenExe}");
        var maven = await _runner.RunAsync(mavenExe, "-version", config.WorkDir, token, environment: environment);
        if (!maven.Success) throw new InvalidOperationException($"Maven 检查失败: ExitCode={maven.ExitCode}");
        if (!IsMavenJava10OrLater(maven.Output)) throw new InvalidOperationException("Maven 当前使用的 Java 不是 10+，请检查 build.env.jdk 和 build.env.mvn");
        ReportProgress?.Invoke(new(3, "Maven", "可用", ProgressState.Passed));
        ReportProgress?.Invoke(new(4, "工程文件", "检查前后端工程"));
        if (!File.Exists(config.Build.Frontend.SolutionPath)) throw new FileNotFoundException($"前端解决方案文件不存在: {config.Build.Frontend.SolutionPath}");
        if (!File.Exists(config.Build.Backend.PomPath)) throw new FileNotFoundException($"后端 parent pom 不存在: {config.Build.Backend.PomPath}");
        ReportProgress?.Invoke(new(4, "工程文件", "前端解决方案、后端 POM 均存在", ProgressState.Passed));
        log("MSBuild、JDK、Maven 和工程文件检查通过");
    }

    private async Task BuildFrontendAsync(CancellationToken token)
    {
        frontendBuildLog("前端编译开始");
        KillProcess("PlantUMesClient");
        KillProcess("msvsmon");
        await BuildFrontendCoreAsync(token);
    }

    private async Task BuildFrontendCoreAsync(CancellationToken token)
    {
        var buildProjects = GetBuildProjects(config.Build.Frontend.SolutionPath, config.Build.Frontend.IgnoreModules);
        var buildTarget = CreateFilteredSolutionIfNeeded(config.Build.Frontend.SolutionPath, config.Build.Frontend.IgnoreModules);
        var formatter = new VisualStudioBuildLogFormatter(buildProjects, config.Build.Frontend.SolutionPath, frontendBuildLog, "Debug", "Any CPU");
        formatter.WriteStartedLines();
        var args = $"{QuoteArg(buildTarget)} /t:Rebuild /p:Configuration=Debug /p:Platform=\"Any CPU\" /m /nologo /verbosity:minimal /consoleloggerparameters:NoSummary";
        var buildOutputLines = new List<string>();
        var runner = new CommandRunner(line =>
        {
            // stdout and stderr callbacks may run concurrently.
            lock (buildOutputLines)
            {
                buildOutputLines.Add(line);
                formatter.Log(line);
            }
        });
        var result = await runner.RunAsync(FindMsBuild(config.Build.Env.Msbuild), args, config.WorkDir, token, logCommand: false);
        if (!result.Success) throw new InvalidOperationException($"前端编译失败, ExitCode={result.ExitCode}");
        token.ThrowIfCancellationRequested();
        var synchronizedCount = SynchronizeFrontendBuildOutputs(buildProjects, buildOutputLines, token);
        frontendBuildLog(FormatRebuildSummary(synchronizedCount, 0, 0));
        frontendBuildLog("前端编译完成");
        log("前端编译完成");
    }

    private int SynchronizeFrontendBuildOutputs(IReadOnlyList<SolutionProject> projects, IReadOnlyList<string> outputLines, CancellationToken token)
    {
        var expectedProjects = projects.Where(project => project.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(project => project.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var primaryOutputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in outputLines)
        {
            var match = Regex.Match(line, @"^\s*(?:\d+>)?\s*(?<name>.+?)\s+->\s+(?<path>.+?)\s*$");
            if (!match.Success) continue;
            var projectName = match.Groups["name"].Value.Trim();
            if (!expectedProjects.Contains(projectName)) continue;
            var outputPath = match.Groups["path"].Value.Trim().Trim('"');
            var extension = Path.GetExtension(outputPath);
            if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            outputPath = Path.GetFullPath(outputPath, config.WorkDir);
            if (primaryOutputs.TryGetValue(projectName, out var previousPath)
                && !previousPath.Equals(outputPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"前端项目主产物路径冲突: {projectName}: {previousPath}, {outputPath}");
            primaryOutputs[projectName] = outputPath;
        }

        // Validate the entire set before overwriting any files. The client's copied
        // dependencies may predate a module's parallel rebuild and are not authoritative.
        var missingProjects = expectedProjects.Where(name => !primaryOutputs.ContainsKey(name)).ToList();
        if (missingProjects.Count > 0)
            throw new InvalidOperationException($"前端项目未确认生成主产物: {string.Join(", ", missingProjects)}。请检查 Debug Any CPU 的生成勾选和 MSBuild 输出，禁止沿用旧 DLL。");
        var outputOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var output in primaryOutputs)
        {
            if (!File.Exists(output.Value)) throw new FileNotFoundException($"前端项目主产物不存在: {output.Key}: {output.Value}", output.Value);
            var fileName = Path.GetFileName(output.Value);
            if (outputOwners.TryGetValue(fileName, out var previousOwner))
                throw new InvalidOperationException($"前端主产物文件名冲突: {fileName}: {previousOwner}, {output.Key}");
            outputOwners[fileName] = output.Key;
        }

        var buildDir = Path.GetFullPath(config.FullPath(config.Build.Frontend.BuildOutputDir));
        Directory.CreateDirectory(buildDir);
        foreach (var output in primaryOutputs)
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(buildDir, Path.GetFileName(output.Value));
            if (!output.Value.Equals(target, StringComparison.OrdinalIgnoreCase)) File.Copy(output.Value, target, true);
            frontendBuildLog($"前端主产物同步: {output.Key}: {output.Value} -> {target}");
        }
        return primaryOutputs.Count;
    }

    private static string FormatRebuildSummary(int succeeded, int failed, int skipped)
    {
        return $"========== 全部重新生成: 成功 {succeeded} 个，失败 {failed} 个，跳过 {skipped} 个 ==========";
    }

    private static IReadOnlyList<SolutionProject> GetBuildProjects(string solutionPath, IReadOnlyCollection<string> ignoreModules)
    {
        var projects = ReadSolutionProjects(solutionPath);
        if (ignoreModules == null || ignoreModules.Count == 0) return projects;

        var ignored = new HashSet<string>(ignoreModules.Where(module => !string.IsNullOrWhiteSpace(module)), StringComparer.OrdinalIgnoreCase);
        return ignored.Count == 0
            ? projects
            : projects.Where(project => !ignored.Contains(project.Name)).ToList();
    }

    private string CreateFilteredSolutionIfNeeded(string solutionPath, IReadOnlyCollection<string> ignoreModules)
    {
        if (ignoreModules == null || ignoreModules.Count == 0) return solutionPath;

        var ignored = new HashSet<string>(ignoreModules.Where(module => !string.IsNullOrWhiteSpace(module)), StringComparer.OrdinalIgnoreCase);
        if (ignored.Count == 0) return solutionPath;

        var allProjects = ReadSolutionProjects(solutionPath);
        var projects = allProjects.Where(project => !ignored.Contains(project.Name)).ToList();
        if (projects.Count == 0) throw new InvalidOperationException("ignoreModules 排除后没有可生成的前端模块");

        var ignoredProjectIds = allProjects
            .Where(project => ignored.Contains(project.Name))
            .Select(project => project.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var sourceSolutionDir = Path.GetDirectoryName(solutionPath)!;
        var filteredPath = Path.Combine(sourceSolutionDir, "frontend-build.sln");
        var filteredDir = Path.GetDirectoryName(filteredPath)!;
        Directory.CreateDirectory(filteredDir);
        var solutionText = File.ReadAllText(solutionPath, Encoding.UTF8);
        var filteredSolution = FilterSolutionText(solutionText, ignoredProjectIds, sourceSolutionDir, filteredDir);
        File.WriteAllText(filteredPath, filteredSolution, Encoding.UTF8);
        frontendBuildLog($"前端忽略模块: {string.Join(", ", ignored)}");
        return filteredPath;
    }

    private static IReadOnlyList<SolutionProject> ReadSolutionProjects(string solutionPath)
    {
        var projects = new List<SolutionProject>();
        foreach (var line in File.ReadLines(solutionPath, Encoding.UTF8))
        {
            var match = Regex.Match(line, "^Project\\(\"\\{[^}]+\\}\"\\) = \"(?<name>[^\"]+)\", \"(?<path>[^\"]+\\.(?:csproj|vdproj))\", \"(?<id>\\{[^}]+\\})\"", RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            var projectPath = match.Groups["path"].Value;
            projects.Add(new SolutionProject(match.Groups["name"].Value, projectPath, match.Groups["id"].Value));
        }
        return projects;
    }

    private static string FilterSolutionText(string solutionText, IReadOnlySet<string> ignoredProjectIds, string sourceSolutionDir, string targetSolutionDir)
    {
        var newline = solutionText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = Regex.Split(solutionText, "\r\n|\n");
        var output = new List<string>(lines.Length);
        var skippingProject = false;

        foreach (var line in lines)
        {
            if (!skippingProject)
            {
                var projectMatch = Regex.Match(line, "^Project\\(\"\\{[^}]+\\}\"\\) = \"[^\"]+\", \"[^\"]+\", \"(?<id>\\{[^}]+\\})\"", RegexOptions.IgnoreCase);
                if (projectMatch.Success && ignoredProjectIds.Contains(projectMatch.Groups["id"].Value))
                {
                    skippingProject = true;
                    continue;
                }
            }

            if (skippingProject)
            {
                if (line.Trim().Equals("EndProject", StringComparison.OrdinalIgnoreCase))
                {
                    skippingProject = false;
                }
                continue;
            }

            if (IsIgnoredProjectReference(line, ignoredProjectIds)) continue;
            output.Add(RewriteProjectPath(line, sourceSolutionDir, targetSolutionDir));
        }

        return string.Join(newline, output);
    }

    private static string RewriteProjectPath(string line, string sourceSolutionDir, string targetSolutionDir)
    {
        var match = Regex.Match(line, "^Project\\(\"(?<type>\\{[^}]+\\})\"\\) = \"(?<name>[^\"]+)\", \"(?<path>[^\"]+\\.(?:csproj|vdproj))\", \"(?<id>\\{[^}]+\\})\"", RegexOptions.IgnoreCase);
        if (!match.Success) return line;

        var projectPath = match.Groups["path"].Value;
        var absoluteProjectPath = Path.IsPathRooted(projectPath)
            ? projectPath
            : Path.GetFullPath(Path.Combine(sourceSolutionDir, projectPath));
        var relativeProjectPath = Path.GetRelativePath(targetSolutionDir, absoluteProjectPath).Replace('/', '\\');
        return $"Project(\"{match.Groups["type"].Value}\") = \"{match.Groups["name"].Value}\", \"{relativeProjectPath}\", \"{match.Groups["id"].Value}\"";
    }

    private static bool IsIgnoredProjectReference(string line, IReadOnlySet<string> ignoredProjectIds)
    {
        foreach (var id in ignoredProjectIds)
        {
            if (line.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        }

        return false;
    }

    private sealed class SolutionProject
    {
        public SolutionProject(string name, string path, string id)
        {
            Name = name;
            Path = path;
            Id = id;
        }

        public string Name { get; }
        public string Path { get; }
        public string Id { get; }
    }

    private sealed class VisualStudioBuildLogFormatter
    {
        private readonly IReadOnlyList<ProjectLogInfo> _projects;
        private readonly Dictionary<string, string> _prefixByName;
        private readonly Action<string> _log;
        private readonly string _configuration;
        private readonly string _platform;
        private string _lastPrefix = "1";

        public VisualStudioBuildLogFormatter(IReadOnlyList<SolutionProject> projects, string solutionPath, Action<string> log, string configuration, string platform)
        {
            var solutionDir = Path.GetDirectoryName(solutionPath)!;
            _projects = projects.Select((project, index) => new ProjectLogInfo(index + 1, project, solutionDir)).ToList();
            _prefixByName = _projects.ToDictionary(project => project.Name, project => project.Prefix, StringComparer.OrdinalIgnoreCase);
            _log = log;
            _configuration = configuration;
            _platform = platform;
        }

        public void WriteStartedLines()
        {
            foreach (var project in _projects)
            {
                _log($"{project.Prefix}>------ 已启动全部重新生成: 项目: {project.Name}, 配置: {_configuration} {_platform} ------");
            }
        }

        public void Log(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            var content = StripNodePrefix(line);
            if (ShouldSkip(content)) return;

            var prefix = FindPrefix(content) ?? _lastPrefix;
            _lastPrefix = prefix;
            _log($"{prefix}>{NormalizeContent(content)}");
        }

        private string? FindPrefix(string line)
        {
            var projectPath = TryReadProjectPathFromLine(line);
            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                var projectByPath = _projects.FirstOrDefault(project => string.Equals(project.ProjectPath, projectPath, StringComparison.OrdinalIgnoreCase));
                if (projectByPath != null) return projectByPath.Prefix;
            }

            var arrowMatch = Regex.Match(line, @"^\s*(?<name>.+?)\s*->");
            if (arrowMatch.Success && _prefixByName.TryGetValue(arrowMatch.Groups["name"].Value.Trim(), out var prefixByArrow))
            {
                return prefixByArrow;
            }

            foreach (var project in _projects)
            {
                if (line.IndexOf(project.ProjectDirectory + "\\", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf(project.ProjectDirectory + "/", StringComparison.OrdinalIgnoreCase) >= 0
                    || line.IndexOf(project.ProjectPath, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return project.Prefix;
                }
            }

            return null;
        }

        private static string StripNodePrefix(string line)
        {
            var match = Regex.Match(line, @"^\s*\d+>\s?(?<content>.*)$");
            return match.Success ? match.Groups["content"].Value : line;
        }

        private static string NormalizeContent(string line)
        {
            return Regex.Replace(line, @"\s+\[[^\]]+\.csproj\]\s*$", string.Empty, RegexOptions.IgnoreCase);
        }

        private static string? TryReadProjectPathFromLine(string line)
        {
            var match = Regex.Match(line, @"\[(?<path>[^\]]+\.csproj)\]\s*$", RegexOptions.IgnoreCase);
            return match.Success ? Path.GetFullPath(match.Groups["path"].Value) : null;
        }

        private static bool ShouldSkip(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) return true;
            if (trimmed.StartsWith("生成启动时间为", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("ValidateSolutionConfiguration:", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("正在生成解决方案配置", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("已完成生成项目", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("项目“", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("椤圭洰\"", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("生成成功", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("生成失败", StringComparison.OrdinalIgnoreCase)) return true;
            if (trimmed.StartsWith("已用时间", StringComparison.OrdinalIgnoreCase)) return true;
            if (Regex.IsMatch(trimmed, @"^\d+\s+个警告", RegexOptions.IgnoreCase)) return true;
            if (Regex.IsMatch(trimmed, @"^\d+\s+个错误", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        private sealed class ProjectLogInfo
        {
            public ProjectLogInfo(int index, SolutionProject project, string solutionDir)
            {
                Prefix = index.ToString();
                Name = project.Name;
                ProjectPath = Path.GetFullPath(Path.Combine(solutionDir, project.Path));
                ProjectDirectory = Path.GetDirectoryName(ProjectPath)!;
            }

            public string Prefix { get; }
            public string Name { get; }
            public string ProjectPath { get; }
            public string ProjectDirectory { get; }
        }
    }

    private async Task PackageBackendAsync(CancellationToken token)
    {
        backendBuildLog("后端打包开始");
        var backendEnvironment = ResolveBackendBuildEnvironment(config.Build.Env.Jdk, config.Build.Env.Mvn);
        backendBuildLog($"后端打包使用 JAVA_HOME={backendEnvironment.JavaHome}");
        await RunRequiredAsync(backendEnvironment.MavenExe, $"-f {QuoteArg(config.Build.Backend.PomPath)} -DskipTests package", config.WorkDir, token, "后端打包失败", environment: backendEnvironment.Environment, runnerLog: backendBuildLog);
        backendBuildLog("后端打包完成");
        log("后端打包完成");
    }

    private static void KillProcess(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            process.Kill();
        }
    }

    private static string FindMsBuild(string configuredPath)
    {
        return ResolveConfiguredExecutable(configuredPath, "MSBuild.exe", "build.env.msbuild");
    }

    private static BackendBuildEnvironment ResolveBackendBuildEnvironment(string configuredJdk, string configuredMaven)
    {
        var javaHome = ResolveConfiguredJdkHome(configuredJdk);
        var javacExe = Path.Combine(javaHome, "bin", "javac.exe");
        var environment = CreateBackendEnvironmentVariables(javaHome);
        var mavenExe = ResolveConfiguredMaven(configuredMaven);
        return new BackendBuildEnvironment(javaHome, javacExe, mavenExe, environment);
    }

    public static IReadOnlyDictionary<string, string> CreateBackendEnvironmentVariables(string javaHome)
    {
        var jdkBin = Path.Combine(javaHome, "bin");
        var currentPath = Environment.GetEnvironmentVariable("PATH");
        var path = string.IsNullOrWhiteSpace(currentPath)
            ? jdkBin
            : jdkBin + Path.PathSeparator + currentPath;
        return new Dictionary<string, string>
        {
            ["JAVA_HOME"] = javaHome,
            ["PATH"] = path
        };
    }

    private static string NormalizeJdkHomePath(string path)
    {
        var javaHome = path.Trim().Trim('"');
        if (File.Exists(javaHome)) javaHome = Path.GetDirectoryName(Path.GetDirectoryName(javaHome)!)!;
        if (Path.GetFileName(javaHome).Equals("bin", StringComparison.OrdinalIgnoreCase)) javaHome = Path.GetDirectoryName(javaHome)!;
        return javaHome;
    }

    private static string ResolveConfiguredExecutable(string configuredPath, string executableName, string configKey)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) throw new FileNotFoundException($"{configKey} 未配置");
        var path = configuredPath.Trim().Trim('"');
        if (File.Exists(path) && Path.GetFileName(path).Equals(executableName, StringComparison.OrdinalIgnoreCase)) return path;
        if (Directory.Exists(path))
        {
            var candidate = Path.Combine(path, executableName);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"配置的 {configKey} 无效: {configuredPath}");
    }

    private static string ResolveConfiguredJdkHome(string configuredJdk)
    {
        if (string.IsNullOrWhiteSpace(configuredJdk)) throw new FileNotFoundException("build.env.jdk 未配置");
        var javaHome = NormalizeJdkHomePath(configuredJdk);
        if (IsJdk10Home(javaHome)) return javaHome;
        throw new FileNotFoundException($"配置的 build.env.jdk 无效或版本低于 10: {configuredJdk}");
    }

    private static string ResolveConfiguredMaven(string configuredMaven)
    {
        if (string.IsNullOrWhiteSpace(configuredMaven)) throw new FileNotFoundException("build.env.mvn 未配置");
        var path = configuredMaven.Trim().Trim('"');
        if (File.Exists(path) && IsMavenExecutable(path)) return path;
        if (Directory.Exists(path))
        {
            var binDir = Path.GetFileName(path).Equals("bin", StringComparison.OrdinalIgnoreCase) ? path : Path.Combine(path, "bin");
            foreach (var fileName in new[] { "mvn.cmd", "mvn.bat", "mvn.exe" })
            {
                var candidate = Path.Combine(binDir, fileName);
                if (File.Exists(candidate)) return candidate;
            }
        }
        throw new FileNotFoundException($"配置的 build.env.mvn 无效: {configuredMaven}");
    }

    private static bool IsMavenExecutable(string path)
    {
        var fileName = Path.GetFileName(path);
        return fileName.Equals("mvn.cmd", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("mvn.bat", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("mvn.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJdk10Home(string javaHome)
    {
        return GetJdkMajorVersion(javaHome) >= 10;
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

    private sealed class BackendBuildEnvironment
    {
        public BackendBuildEnvironment(string javaHome, string javacExe, string mavenExe, IReadOnlyDictionary<string, string> environment)
        {
            JavaHome = javaHome;
            JavacExe = javacExe;
            MavenExe = mavenExe;
            Environment = environment;
        }

        public string JavaHome { get; private set; }
        public string JavacExe { get; private set; }
        public string MavenExe { get; private set; }
        public IReadOnlyDictionary<string, string> Environment { get; private set; }
    }

    private static bool IsJavac10OrLater(string output)
    {
        var match = Regex.Match(output, @"javac\s+(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) && major >= 10;
    }

    private static bool IsMavenJava10OrLater(string output)
    {
        var match = Regex.Match(output, @"Java version:\s+(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) && major >= 10;
    }

    private async Task RunRequiredAsync(string fileName, string args, string workDir, CancellationToken token, string error, string? displayArgs = null, IReadOnlyDictionary<string, string>? environment = null, Action<string>? runnerLog = null)
    {
        var runner = runnerLog == null ? _runner : new CommandRunner(runnerLog);
        CommandResult result;
        try
        {
            result = await runner.RunAsync(fileName, args, workDir, token, displayArgs, environment);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"{error}: 未找到命令 {fileName}", ex);
        }
        if (!result.Success) throw new InvalidOperationException($"{error}, ExitCode={result.ExitCode}");
    }

    public async Task TestConnectionsAsync(CancellationToken token)
    {
        var errors = config.ValidateForConnectionTest();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);
        ReportProgress?.Invoke(new(0, "数据库", "连接数据库并读取版本"));
        new VersionUpdateService(config, detailLog).TestDatabase();
        ReportProgress?.Invoke(new(0, "数据库", "连接正常", ProgressState.Passed));
        await TestRemoteConnectionsAsync(config.Remote.EffectiveServers(), SshCommandResultAsync, detailLog, token, ReportProgress);
        log("数据库、SSH 和服务状态检查成功");
    }

    internal static async Task TestRemoteConnectionsAsync(
        IReadOnlyList<RemoteServerConfig> servers,
        Func<RemoteServerConfig, string, CancellationToken, Task<CommandResult>> execute,
        Action<string> log,
        CancellationToken token,
        Action<ProgressItem>? reportProgress = null)
    {
        for (var i = 0; i < servers.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var remote = servers[i];
            reportProgress?.Invoke(new(i + 1, remote.DisplayName, "等待 SSH 连接"));
            CommandResult sshResult;
            try
            {
                sshResult = await execute(remote, "echo PLANTUMES_RELEASE_CONSOLE_SSH_OK", token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"[{remote.DisplayName}] SSH 连接测试失败: {ex.Message}", ex);
            }
            if (!sshResult.Success)
            {
                throw new InvalidOperationException($"[{remote.DisplayName}] SSH 连接测试失败, ExitCode={sshResult.ExitCode}");
            }
            log($"[{remote.DisplayName}] SSH 连接正常");
            reportProgress?.Invoke(new(i + 1, remote.DisplayName, "SSH 正常 · 等待服务响应"));

            CommandResult serviceResult;
            try
            {
                serviceResult = await execute(remote, SystemctlCommand(remote, "is-active"), token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"[{remote.DisplayName}] {remote.ServiceName} 状态检查失败: {ex.Message}", ex);
            }
            var status = NormalizeSystemctlStatus(serviceResult.Output);
            if (string.IsNullOrWhiteSpace(status)) status = "unknown";
            log($"[{remote.DisplayName}] {remote.ServiceName} 状态: {status}");
            if (serviceResult.ExitCode != 0 || status != "active")
            {
                throw new InvalidOperationException($"[{remote.DisplayName}] {remote.ServiceName} 未正常运行，当前状态: {status}");
            }
            reportProgress?.Invoke(new(i + 1, remote.DisplayName, "SSH 正常 · 服务运行中", ProgressState.Passed));
        }
    }

    public async Task CheckServiceStatusAsync(CancellationToken token)
    {
        await ReadServiceStatusAsync(token);
    }

    internal Task<ServiceStatusReport> ReadServiceStatusAsync(CancellationToken token) =>
        ReadServiceStatusAsync(token, SshCommandResultAsync);

    internal async Task<ServiceStatusReport> ReadServiceStatusAsync(CancellationToken token,
        Func<RemoteServerConfig, string, CancellationToken, Task<CommandResult>> execute)
    {
        var errors = config.ValidateForSshTest();
        if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException(errors);

        var activeServices = 0;
        var commandFailures = 0;
        var issues = new List<string>();
        var servers = config.Remote.EffectiveServers();
        detailLog($"开始检查服务器服务状态，服务器数量: {servers.Count}");

        for (var i = 0; i < servers.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var remote = servers[i];
            ReportProgress?.Invoke(new(i + 1, remote.DisplayName, "等待服务响应"));
            try
            {
                detailLog($"[{remote.DisplayName}] 检查服务状态: {remote.ServiceName}");
                var result = await execute(remote, SystemctlCommand(remote, "is-active"), token);
                var status = NormalizeSystemctlStatus(result.Output);
                if (string.IsNullOrWhiteSpace(status)) status = "unknown";
                detailLog($"[{remote.DisplayName}] {remote.ServiceName} 状态: {status}, ExitCode={result.ExitCode}");
                var description = $"[{remote.DisplayName}] {remote.ServiceName}　{status}";
                log(description);

                if (result.ExitCode == 0 && status == "active")
                {
                    activeServices++;
                    ReportProgress?.Invoke(new(i + 1, remote.DisplayName, $"{remote.ServiceName} 运行中", ProgressState.Passed));
                }
                else
                {
                    ReportProgress?.Invoke(new(i + 1, remote.DisplayName, $"{remote.ServiceName} {status} · 读取异常详情"));
                    await execute(remote, SystemctlCommand(remote, "status"), token);
                    issues.Add($"{description}，退出码 {result.ExitCode}");
                    ReportProgress?.Invoke(new(i + 1, remote.DisplayName,
                        $"{remote.ServiceName} 异常 ({status})，退出码 {result.ExitCode}", ProgressState.Failed));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                commandFailures++;
                var failure = $"[{remote.DisplayName}] 服务状态检查失败: {ex.Message}";
                issues.Add(failure);
                log(failure);
                ReportProgress?.Invoke(new(i + 1, remote.DisplayName, $"服务状态检查失败，{ex.Message}", ProgressState.Failed));
            }
        }

        log($"服务状态检查完成：共检查 {servers.Count} 台，active {activeServices} 台，非 active {issues.Count} 台");
        if (commandFailures > 0) log($"其中检查失败 {commandFailures} 台，已计入非 active");
        return new ServiceStatusReport(activeServices, issues);
    }

    private async Task ScpDownloadAsync(RemoteServerConfig remote, ReusableRemoteClient<ScpClient> scpDownloadClient, string remotePath, string localPath, CancellationToken token, string error)
    {
        await SshNetDownloadAsync(remote, scpDownloadClient, remotePath, localPath, token, error);
        detailLog($"[{remote.DisplayName}] 下载完成: {Path.GetFileName(localPath)}");
    }

    private async Task ScpUploadAsync(RemoteServerConfig remote, ReusableRemoteClient<ScpClient> scpUploadClient, string localPath, string remotePath, CancellationToken token)
    {
        await SshNetUploadAsync(remote, scpUploadClient, localPath, remotePath, token, $"[{remote.DisplayName}] 文件上传失败");
        detailLog($"[{remote.DisplayName}] 上传完成: {Path.GetFileName(localPath)}");
    }

    private async Task SshCommandAsync(RemoteServerConfig remote, string command, CancellationToken token, string error)
    {
        var result = await SshCommandResultAsync(remote, command, token);
        if (!result.Success) throw new InvalidOperationException($"{error}, ExitCode={result.ExitCode}");
    }

    private async Task ServiceControlCommandAsync(RemoteServerConfig remote, string action, CancellationToken token, string error)
    {
        var command = SystemctlCommand(remote, action);
        if (!ShouldUseSecondPasswordCheck(remote, action))
        {
            await SshCommandAsync(remote, command, token, error);
            return;
        }

        detailLog($"[{remote.DisplayName}] {remote.ServiceName} {action} 需要二次身份认证");
        var result = await SshNetSecondPasswordCommandResultAsync(remote, command, token);
        if (!result.Success) throw new InvalidOperationException($"{error}，二次身份认证或命令执行失败, ExitCode={result.ExitCode}");
        detailLog($"[{remote.DisplayName}] 二次身份认证及命令执行成功");
    }

    private async Task<CommandResult> SshCommandResultAsync(RemoteServerConfig remote, string command, CancellationToken token)
    {
        return await SshNetCommandResultAsync(remote, command, token, true);
    }

    private async Task<CommandResult> SshCommandResultQuietAsync(RemoteServerConfig remote, string command, CancellationToken token)
    {
        return await SshNetCommandResultAsync(remote, command, token, false);
    }

    private ConnectionInfo PasswordConnectionInfo(SshConfig ssh)
    {
        return new ConnectionInfo(ssh.Host, ssh.Port, ssh.Username,
            new PasswordAuthenticationMethod(ssh.Username, ssh.Password))
        {
            Timeout = TimeSpan.FromSeconds(NormalizeTimeoutSeconds(config.Remote.ConnectTimeoutSeconds, 30))
        };
    }

    private TimeSpan OperationTimeout()
    {
        return TimeSpan.FromSeconds(NormalizeTimeoutSeconds(config.Remote.OperationTimeoutSeconds, 300));
    }

    private ReusableRemoteClient<ScpClient> CreateReusableScpClient(RemoteServerConfig remote)
    {
        return new ReusableRemoteClient<ScpClient>(() =>
        {
            var client = new ScpClient(PasswordConnectionInfo(remote.Ssh));
            client.OperationTimeout = OperationTimeout();
            return client;
        });
    }

    private static int NormalizeTimeoutSeconds(int configuredSeconds, int defaultSeconds)
    {
        return configuredSeconds > 0 ? configuredSeconds : defaultSeconds;
    }

    private async Task<CommandResult> SshNetCommandResultAsync(RemoteServerConfig remote, string command, CancellationToken token, bool logCommandOutput)
    {
        if (logCommandOutput) detailLog($"> ssh {remote.Ssh.Host}:{remote.Ssh.Port} {QuoteArg(command)}");
        try
        {
            return await Task.Run(async () =>
            {
                using var client = new SshClient(PasswordConnectionInfo(remote.Ssh));
                token.ThrowIfCancellationRequested();
                client.Connect();
                token.ThrowIfCancellationRequested();
                using var sshCommand = client.CreateCommand(command);
                sshCommand.CommandTimeout = OperationTimeout();
                await sshCommand.ExecuteAsync(token);
                var output = (sshCommand.Result ?? string.Empty) + (sshCommand.Error ?? string.Empty);
                if (logCommandOutput)
                {
                    LogSshNetOutput(sshCommand.Result);
                    LogSshNetOutput(sshCommand.Error);
                }
                return new CommandResult(sshCommand.ExitStatus ?? -1, output);
            }, CancellationToken.None);
        }
        catch (SshAuthenticationException ex)
        {
            throw new InvalidOperationException($"SSH 认证失败，请检查用户名、密码以及服务器是否允许密码登录。{ex.Message}", ex);
        }
        catch (SshConnectionException ex)
        {
            throw new InvalidOperationException($"SSH 连接失败，请检查主机、端口和网络。{ex.Message}", ex);
        }
    }

    private async Task SshNetDownloadAsync(RemoteServerConfig remote, ReusableRemoteClient<ScpClient> scpDownloadClient, string remotePath, string localPath, CancellationToken token, string error)
    {
        var completed = false;
        try
        {
            await CancelableRemoteOperation.RunAsync(
                () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
                    var client = scpDownloadClient.GetOrCreate();
                    token.ThrowIfCancellationRequested();
                    if (!client.IsConnected)
                    {
                        detailLog($"[{remote.DisplayName}] 正在建立共享 SCP 下载连接...");
                        client.Connect();
                    }
                    token.ThrowIfCancellationRequested();
                    detailLog($"[{remote.DisplayName}] 开始下载: {Path.GetFileName(localPath)}");
                    using var target = File.Create(localPath);
                    client.Download(remotePath, target);
                    return 0;
                },
                scpDownloadClient.Reset,
                token);
            completed = true;
        }
        catch (SshAuthenticationException ex)
        {
            throw new InvalidOperationException($"{error}: 认证失败，请检查用户名、密码以及服务器是否允许密码登录。{ex.Message}", ex);
        }
        catch (SshConnectionException ex)
        {
            throw new InvalidOperationException($"{error}: 连接失败，请检查主机、端口和网络。{ex.Message}", ex);
        }
        catch (SshOperationTimeoutException ex)
        {
            throw new InvalidOperationException($"{error}: 传输超时，请调大 remote.operationTimeoutSeconds 或检查网络。{ex.Message}", ex);
        }
        catch (ScpException ex)
        {
            throw new InvalidOperationException($"{error}: SCP 传输失败，请检查远端路径、权限和网络。{ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"{error}: 本地文件或网络流异常。{ex.Message}", ex);
        }
        catch (TimeoutException ex)
        {
            throw new InvalidOperationException($"{error}: 传输超时。{ex.Message}", ex);
        }
        finally
        {
            if (!completed)
            {
                scpDownloadClient.Reset();
                if (File.Exists(localPath)) TryDeleteFile(localPath);
            }
        }
    }

    private async Task<CommandResult> SshNetSecondPasswordCommandResultAsync(RemoteServerConfig remote, string command, CancellationToken token)
    {
        detailLog($"> ssh {remote.Ssh.Host}:{remote.Ssh.Port} {QuoteArg(command)} [二次身份认证]");
        try
        {
            return await Task.Run(async () =>
            {
                using var client = new SshClient(PasswordConnectionInfo(remote.Ssh));
                token.ThrowIfCancellationRequested();
                client.Connect();
                token.ThrowIfCancellationRequested();
                using var shell = client.CreateShellStream("xterm", 80, 24, 800, 600, 4096);
                var output = new StringBuilder();
                var passwordSubmitted = false;
                var startedAt = Stopwatch.StartNew();
                shell.WriteLine(BuildSecondPasswordCommand(command));

                while (startedAt.Elapsed < OperationTimeout())
                {
                    token.ThrowIfCancellationRequested();
                    if (shell.DataAvailable)
                    {
                        output.Append(shell.Read());
                        var promptCount = CountSecondPasswordPrompts(output.ToString());
                        if (promptCount > 0 && !passwordSubmitted)
                        {
                            shell.WriteLine(remote.Ssh.Password);
                            passwordSubmitted = true;
                        }
                        else if (promptCount > 1)
                        {
                            return SecondPasswordCommandResult(1, output.ToString(), remote.Ssh.Password);
                        }

                        var exitCode = ParseSecondPasswordExitCode(output.ToString());
                        if (exitCode >= 0)
                        {
                            return SecondPasswordCommandResult(exitCode, output.ToString(), remote.Ssh.Password);
                        }
                    }

                    await Task.Delay(50, token);
                }

                return SecondPasswordCommandResult(-1, output.ToString(), remote.Ssh.Password);
            }, CancellationToken.None);
        }
        catch (SshAuthenticationException ex)
        {
            throw new InvalidOperationException($"SSH 认证失败，请检查用户名、密码以及服务器是否允许密码登录。{ex.Message}", ex);
        }
        catch (SshConnectionException ex)
        {
            throw new InvalidOperationException($"SSH 连接失败，请检查主机、端口和网络。{ex.Message}", ex);
        }
    }

    private CommandResult SecondPasswordCommandResult(int exitCode, string output, string password)
    {
        var safeOutput = RedactSecondPassword(output, password);
        return new CommandResult(exitCode, safeOutput);
    }

    private async Task SshNetUploadAsync(RemoteServerConfig remote, ReusableRemoteClient<ScpClient> scpUploadClient, string localPath, string remotePath, CancellationToken token, string error)
    {
        var completed = false;
        try
        {
            await CancelableRemoteOperation.RunAsync(
                () =>
                {
                    var client = scpUploadClient.GetOrCreate();
                    token.ThrowIfCancellationRequested();
                    if (!client.IsConnected)
                    {
                        detailLog($"[{remote.DisplayName}] 正在建立共享 SCP 上传连接...");
                        client.Connect();
                    }
                    token.ThrowIfCancellationRequested();
                    detailLog($"[{remote.DisplayName}] 开始上传: {Path.GetFileName(localPath)}");
                    using var source = File.OpenRead(localPath);
                    client.Upload(source, remotePath);
                    return 0;
                },
                scpUploadClient.Reset,
                token);
            completed = true;
        }
        catch (SshAuthenticationException ex)
        {
            throw new InvalidOperationException($"{error}: 认证失败，请检查用户名、密码以及服务器是否允许密码登录。{ex.Message}", ex);
        }
        catch (SshConnectionException ex)
        {
            throw new InvalidOperationException($"{error}: 连接失败，请检查主机、端口和网络。{ex.Message}", ex);
        }
        catch (SshOperationTimeoutException ex)
        {
            throw new InvalidOperationException($"{error}: 传输超时，请调大 remote.operationTimeoutSeconds 或检查网络。{ex.Message}", ex);
        }
        catch (ScpException ex)
        {
            throw new InvalidOperationException($"{error}: SCP 传输失败，请检查远端路径、权限和网络。{ex.Message}", ex);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"{error}: 本地文件或网络流异常。{ex.Message}", ex);
        }
        catch (TimeoutException ex)
        {
            throw new InvalidOperationException($"{error}: 传输超时。{ex.Message}", ex);
        }
        finally
        {
            if (!completed)
            {
                scpUploadClient.Reset();
            }
        }
    }

    private void LogSshNetOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return;
        foreach (var line in output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            detailLog(line);
        }
    }

    private static void TryDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch
        {
        }
    }

    private IReadOnlyList<BackendJarCandidate> GetBackendJarCandidates()
    {
        var ulib = config.FullPath(config.Build.Backend.BuildOutputDir);
        if (!Directory.Exists(ulib)) throw new DirectoryNotFoundException($"ulib 目录不存在: {ulib}");
        var jars = Directory.EnumerateFiles(ulib, "*.jar", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName)
            .ToList();
        if (jars.Count == 0) throw new FileNotFoundException($"ulib 未找到 JAR: {ulib}");

        return jars.Select(jar => new BackendJarCandidate(jar, Path.GetFileName(jar), File.GetLastWriteTime(jar), true)).ToList();
    }

    private List<string> CopySelectedJars(IReadOnlyList<string> selectedJars, string uploadDir)
    {
        var prepared = new List<string>();
        foreach (var jar in selectedJars.OrderBy(Path.GetFileName))
        {
            if (!File.Exists(jar)) throw new FileNotFoundException($"选择的 JAR 不存在: {jar}");
            var target = Path.Combine(uploadDir, Path.GetFileName(jar));
            File.Copy(jar, target, true);
            prepared.Add(target);
        }
        return prepared;
    }

    private void AddPreparedBackendJars(IEnumerable<string> jars)
    {
        foreach (var jar in jars)
        {
            _preparedBackendJars.RemoveAll(existing =>
                string.Equals(Path.GetFileName(existing), Path.GetFileName(jar), StringComparison.OrdinalIgnoreCase));
            _preparedBackendJars.Add(jar);
        }
    }

    private async Task<IReadOnlyList<string>> BackupServerJarsAsync(RemoteServerConfig remote, ReusableRemoteClient<ScpClient> scpDownloadClient, string backupDir, CancellationToken token)
    {
        var jars = GetBackendJarCandidates();
        var backups = new List<string>();
        foreach (var jar in jars)
        {
            var remoteJarPath = CombineRemote(BackendJarDir(remote.Server), jar.FileName);
            var backupJar = Path.Combine(backupDir, jar.FileName);
            await ScpDownloadAsync(remote, scpDownloadClient, remoteJarPath, backupJar, token, $"[{remote.DisplayName}] 服务器 JAR 下载失败");
            backups.Add(backupJar);
        }
        return backups;
    }

    private void ClearDirectory(string path)
    {
        Directory.CreateDirectory(path);
        foreach (var file in Directory.EnumerateFiles(path)) TryDeleteFile(file);
        foreach (var directory in Directory.EnumerateDirectories(path)) TryDeleteDirectoryRecursive(directory);
    }

    private void TryDeleteFile(string file)
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                return;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            Thread.Sleep(200);
        }
        ReportCleanupWarning($"清理跳过（被占用）: {file}");
    }

    private void TryDeleteDirectoryRecursive(string dir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir)) TryDeleteFile(file);
            foreach (var sub in Directory.EnumerateDirectories(dir)) TryDeleteDirectoryRecursive(sub);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        for (var i = 0; i < 5; i++)
        {
            try { Directory.Delete(dir, false); return; }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            Thread.Sleep(200);
        }
        ReportCleanupWarning($"清理跳过（被占用）: {dir}");
    }

    private void ReportCleanupWarning(string detail)
    {
        detailLog(detail);
        if (_cleanupWarningReported) return;
        _cleanupWarningReported = true;
        log("部分文件未能清理，详情见磁盘日志。");
    }

    private static string CombineRemote(string dir, string fileName)
    {
        return dir.TrimEnd('/') + "/" + fileName.TrimStart('/');
    }

    private string FrontendZipPath(ServerConfig server)
    {
        return CombineRemote(CombineRemote(server.BuildPath, "UpgradeFile"), config.Remote.UpdateFileName);
    }

    private static string BackendJarDir(ServerConfig server)
    {
        return CombineRemote(server.BuildPath, "ulib");
    }

    private static string QuoteArg(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
