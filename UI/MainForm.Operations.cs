namespace PlantUMESReleaseConsole;

partial class MainForm
{
    private bool _deploying;
    private bool _pauseRequested;
    private int _completedServers;
    private TaskCompletionSource? _resume;
    private ProgressLogGroup? _progressLog;
    private bool _updatingVersion;
    private bool CanPause => _deploying && _resume == null && _completedServers + 1 < _config.Remote.EffectiveServers().Count;

    private static string ReleaseWorkflowHint() =>
        "环境检查(可选) -> 测试连接(可选) -> 1 编译打包 -> 2 替换生成 -> 3 执行发版";

    private static string ReleaseStepCompletionHint(string step) => step switch
    {
        "environment" => "环境检查已完成，请执行测试连接(可选)或 1 编译打包",
        "connection" => "测试连接已完成，请执行 1 编译打包",
        "build" => "1 编译打包已完成，请执行 2 替换生成",
        "generate" => "2 替换生成已完成，请执行 3 执行发版",
        "deploy" => "版本发布成功，流程结束",
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };

    private ReleasePipeline CreatePipeline()
    {
        var workspace = _workspace ?? throw new InvalidOperationException("请先选择发版环境");
        Action<string> summary = _progressLog is CheckLogGroup or BuildLogGroup ? _log.Detail : _log.Summary;
        return new ReleasePipeline(_config, summary, _log.Frontend, _log.Backend, workspace, _log.Detail)
        {
            ReportProgress = _progressLog == null ? null : _progressLog.Report,
            SelectReleaseFiles = SelectReleaseFiles,
            DeploymentProgress = UpdateDeploymentCount,
            BeforeNextServerAsync = WaitBeforeNextServerAsync
        };
    }

    private ReleaseFileSelectionResult? SelectReleaseFiles(
        IReadOnlyList<FrontendReplaceCandidate> clients, IReadOnlyList<BackendJarCandidate> jars)
    {
        if (InvokeRequired) return (ReleaseFileSelectionResult?)Invoke(() => SelectReleaseFiles(clients, jars));
        using var dialog = new ReplaceFileSelectionForm(clients, jars, _theme);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Selection : null;
    }

    private Task CheckEnvironmentAsync() => RunOperationAsync("环境检查", async token =>
    {
        var pipeline = CreatePipeline();
        await Task.Run(() => pipeline.CheckEnvironmentAsync(token), token);
        SetStatus(ReleaseStepCompletionHint("environment"));
    }, check: _check, checkCount: 4);

    private Task TestConnectionsAsync() => RunOperationAsync("测试连接", async token =>
    {
        var pipeline = CreatePipeline();
        await Task.Run(() => pipeline.TestConnectionsAsync(token), token);
        SetStatus(ReleaseStepCompletionHint("connection"));
    }, check: _connect);

    private Task CheckServiceStatusAsync() => RunOperationAsync("服务状态", async token =>
    {
        var pipeline = CreatePipeline();
        var report = await Task.Run(() => pipeline.ReadServiceStatusAsync(token), token);
        var healthy = report.Issues.Count == 0;
        var summary = $"{report.Active} 台服务正常，{report.Issues.Count} 台异常";
        foreach (var issue in report.Issues) _log.Detail(issue);
        SetStatus(summary, failed: !healthy);
    }, check: _services);

    private Task RefreshVersionsAsync(bool initial = false) => RunOperationAsync("刷新版本", async token =>
    {
        _localVersion.Text = _serverVersion.Text = "—";
        var service = new VersionUpdateService(_config, _log.Detail)
        {
            ReportProgress = _progressLog == null ? null : _progressLog.Report
        };
        var info = await Task.Run(service.ReadCurrentVersion, token);
        token.ThrowIfCancellationRequested();
        _localVersion.Text = info.LocalClientVersion;
        _serverVersion.Text = info.ServerMesVersion;
        if (initial) _log.Summary($"本地客户端 {info.LocalClientVersion}　MES {info.ServerMesVersion}");
        SetStatus("版本已刷新");
    }, showFailureDialog: false, check: initial ? null : _refresh, checkCount: 2);

    private string TargetVersion()
    {
        var version = _targetVersion.Input.Text.Trim();
        return version.Length == 0 ? "" : new VersionUpdateService(_config, _log.Summary).NormalizeVersion(version);
    }

    private Task BuildAsync() => RunOperationAsync("编译打包", async token =>
    {
        var version = TargetVersion();
        if (version.Length == 0) throw new InvalidOperationException("请填写目标版本");
        _prepared = null;
        _published = false;
        _builtVersion = string.Empty;
        UpdateActions();
        var pipeline = CreatePipeline();
        await Task.Run(() => pipeline.BuildAsync(version, token), token);
        _builtVersion = version;
        _localVersion.Text = version;
        SetStatus(ReleaseStepCompletionHint("build"));
    }, step: _build);

    private Task GenerateAsync() => RunOperationAsync("替换生成", async token =>
    {
        _published = false;
        _prepared = null;
        UpdateActions();
        // 仅在生成完整成功后启用发版。取消选择和中途失败都不能复用上一批次。
        var candidate = CreatePipeline();
        candidate.SetTargetVersion(TargetVersion());
        var extras = new ExtraReleaseFiles(_frontend.Files.ToArray(), _backend.Files.ToArray());
        await Task.Run(() => candidate.GenerateAsync(extras, token), token);
        token.ThrowIfCancellationRequested();
        candidate.ReportProgress = null;
        _prepared = candidate;
        SetStatus(ReleaseStepCompletionHint("generate"));
    }, step: _generate);

    private async Task DeployAsync()
    {
        if (_workspace == null || _prepared == null || _published) return;
        var pipeline = _prepared;
        var target = TargetVersion();
        if (target.Length == 0)
        {
            SetStatus("发版前请填写目标版本", failed: true);
            _targetVersion.Input.Focus();
            return;
        }
        pipeline.SetTargetVersion(target);
        using (var dialog = new DeployConfirmationForm(_theme, _workspace, _config, pipeline,
            _serverVersion.Text == "—" ? "" : _serverVersion.Text, _resume == null ? 0 : _completedServers))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
        }
        if (_resume != null)
        {
            _resume.TrySetResult();
            return;
        }

        await RunOperationAsync("执行发版", async token =>
        {
            _deploying = true;
            _completedServers = 0;
            // 发布包可重复使用，重试发版时只更新本次操作的日志。
            pipeline.ReportProgress = ReportDeploymentStage;
            _log.Detail($"环境 {_workspace.ProfileId}　目标版本 {target}　共 {_config.Remote.EffectiveServers().Count} 台服务器");
            try
            {
                await pipeline.DeployAsync(token);
                _published = true;
                _serverVersion.Text = target;
                SetStatus(ReleaseStepCompletionHint("deploy"));
            }
            finally
            {
                _deploying = false;
                _updatingVersion = false;
                pipeline.ReportProgress = null;
                _pauseRequested = false;
                _resume = null;
            }
        }, step: _deploy);
    }

    private void ReportDeploymentStage(ProgressItem item)
    {
        if (_progressLog is not DeployLogGroup group) return;
        group.Report(item);
        if (!group.IsVersionUpdate(item) || item.State != ProgressState.Running) return;

        // 数据库写入不支持中途撤销。版本核对期间仍然允许用户查看、复制日志。
        _updatingVersion = true;
        _completedServers = group.ServerCount;
        SetStatus("正在更新 MES 版本");
        RefreshLogAndTime();
    }

    private void UpdateDeploymentCount(int completed, int total, string server)
    {
        _completedServers = completed;
        SetStatus(completed == total ? $"{total} 台服务器已完成部署" :
            $"正在部署 {ConfigurationDisplay.Identifier(server)}　 {completed} / {total} 台已完成");
    }

    private async Task WaitBeforeNextServerAsync(int completed, CancellationToken token)
    {
        if (!_pauseRequested) return;
        _pauseRequested = false;
        _completedServers = completed;
        _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var message = $"已暂停　{completed} / {_config.Remote.EffectiveServers().Count} 台已完成";
        SetStatus(message);
        if (_progressLog is DeployLogGroup group) group.Pause(completed);
        _log.Detail(message);
        RefreshLogAndTime();
        await _resume.Task.WaitAsync(token);
        _resume = null;
        _log.Detail("继续部署剩余服务器");
    }

    private void StopCurrent()
    {
        if (_cts == null || _pauseRequested || _updatingVersion) return;
        if (CanPause)
        {
            _pauseRequested = true;
            SetStatus("当前服务器验证完成后暂停后续发布");
            return;
        }
        if (_deploying && MessageBox.Show(this,
            "中止发版可能导致服务未启动或各服务器版本不一致。确认中止任务？", "停止发版",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (_cts == null || _updatingVersion) return;
        _cts.Cancel();
        SetStatus("正在停止任务");
    }

    private async Task RunOperationAsync(string title, Func<CancellationToken, Task> operation,
        bool showFailureDialog = true, ConsoleButton? step = null, ConsoleButton? check = null, int? checkCount = null)
    {
        if (_workspace == null || !_operationGate.TryEnter()) return;
        using var source = new CancellationTokenSource();
        _cts = source;
        try
        {
            _elapsedTime.Restart();
            _elapsedSeconds = -1;
            _logs.ShowOverview();
            if (check != null)
            {
                _progressLog = new CheckLogGroup(_log, title, check.Glyph,
                    checkCount ?? _config.Remote.EffectiveServers().Count, servers: checkCount == null);
            }
            else if (step == _build) _progressLog = new BuildLogGroup(_log, title, step.Glyph);
            else if (step == _generate) _progressLog = new GenerateLogGroup(_log, title, step.Glyph);
            else if (step == _deploy) _progressLog = new DeployLogGroup(_log, title, step.Glyph,
                _workspace.DisplayName, _config.Remote.EffectiveServers());
            else _log.Detail(title);
            _logs.SetProgressActive(_progressLog != null);
            SetStatus(title + "中…");
            await operation(source.Token);
            _progressLog?.Finish(ProgressState.Passed);
        }
        catch (OperationCanceledException)
        {
            SetStatus("已停止");
            if (_progressLog == null) _log.Summary($"{title}已停止");
            else
            {
                _progressLog.Finish(ProgressState.Stopped);
                _log.Detail($"{title}已停止");
            }
        }
        catch (Exception ex)
        {
            var reason = _log.Redact($"{title}失败，{ex.Message}");
            if (ex is FileNotFoundException { FileName: { } file }) _log.Detail($"未找到文件: {file}");
            SetStatus(reason, failed: true);
            if (_progressLog == null) _log.Error(reason);
            else
            {
                _progressLog.Finish(ProgressState.Failed, _log.Redact(ex.Message));
                _log.Detail(reason);
                _logs.RefreshStep(_progressLog.Current);
            }
            if (showFailureDialog) MessageBox.Show(this, reason, "执行失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _elapsedTime.Stop();
            if (_progressLog != null)
            {
                _logs.RefreshStep(_progressLog.Current);
                _logs.SetProgressActive(false);
                _progressLog = null;
            }
            _cts = null;
            _operationGate.Exit();
            UpdateActions();
            RefreshLogAndTime();
        }
    }
}
