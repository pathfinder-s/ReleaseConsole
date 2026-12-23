namespace PlantUMESReleaseConsole;

internal sealed class BuildLogGroup(ReleaseLog log, string title, string icon)
    : ProgressLogGroup(log, log.BeginStep(title, icon))
{
    protected override string OnProgress(ProgressItem item)
    {
        var running = Rows.Where(row => row.Progress?.State == ProgressState.Running).Select(row => row.Label);
        var status = string.Join(" · ", running);
        Heading.Status = Rows.Any(row => row.Progress?.State == ProgressState.Failed) ? "编译失败" : "进行中";
        return status.Length > 0 ? status : Heading.Status;
    }

    protected override void OnFinished(ProgressState state)
    {
        Heading.State = state;
        Heading.Status = state switch
        {
            ProgressState.Passed => "编译完成",
            ProgressState.Stopped => "已停止",
            _ => "编译失败"
        };
    }
}

internal sealed class GenerateLogGroup(ReleaseLog log, string title, string icon)
    : ProgressLogGroup(log, log.BeginStep(title, icon))
{
    protected override string OnProgress(ProgressItem item)
    {
        Heading.Status = item.State == ProgressState.Paused ? "等待选择" : "生成中";
        return item.State == ProgressState.Paused ? "等待确认替换文件" : item.Name;
    }

    protected override void OnFinished(ProgressState state)
    {
        Heading.State = state;
        Heading.Status = state switch
        {
            ProgressState.Passed => "发布包已就绪",
            ProgressState.Stopped => "已停止",
            _ => "生成失败 · 未生成发布包"
        };
    }
}

internal sealed class DeployLogGroup : ProgressLogGroup
{
    private readonly IReadOnlyList<RemoteServerConfig> _servers;
    private int _verified;
    private int _attempted;
    public int ServerCount => _servers.Count;
    private string VerificationSummary => $"{_verified} / {ServerCount} 台已验证";

    public DeployLogGroup(ReleaseLog log, string title, string icon, string environment,
        IReadOnlyList<RemoteServerConfig> servers) : base(log, log.BeginStep(title, icon))
    {
        _servers = servers;
        Report(new(0, "发布范围", environment, ProgressState.Info));
    }

    public bool IsVersionUpdate(ProgressItem item) => item.Index == ServerCount + 1;

    // 暂停时显示下一台，继续时直接在该行开始更新。已经通过的服务器不再变动。
    public void Pause(int completed)
    {
        Report(new(completed + 1, _servers[completed].DisplayName, "已暂停 · 继续时从本台开始", ProgressState.Paused));
    }

    protected override string OnProgress(ProgressItem item)
    {
        Heading.State = item.State == ProgressState.Paused ? ProgressState.Paused : ProgressState.Running;
        if (IsVersionUpdate(item))
        {
            Heading.Status = $"{VerificationSummary} · 正在更新版本";
            return "正在更新 MES 版本";
        }
        if (item.State == ProgressState.Running) _attempted = item.Index;
        if (item.State == ProgressState.Passed) _verified = _attempted = item.Index;
        if (item.State == ProgressState.Paused)
        {
            Heading.Status = $"已暂停 · {VerificationSummary}";
            return $"已暂停 · 继续时从 {item.Name} 开始";
        }
        Heading.Status = VerificationSummary;
        return item.Index == 0 ? VerificationSummary : $"{item.Name}　第 {item.Index} / {ServerCount} 台 · {item.Message}";
    }

    protected override void OnFinished(ProgressState state)
    {
        Heading.State = state;
        if (state == ProgressState.Passed)
        {
            Heading.Status = $"发布完成 · {VerificationSummary}";
            return;
        }
        var current = Current?.Progress;
        var stopped = state == ProgressState.Stopped;
        if (current != null && IsVersionUpdate(current))
        {
            Heading.Status = $"{VerificationSummary} · 版本更新{(stopped ? "已停止" : "失败")}";
            return;
        }
        var remaining = ServerCount - _attempted;
        Heading.Status = stopped || _attempted == _verified
            ? $"{(stopped ? "已停止" : "发版失败")} · {VerificationSummary}"
            : $"{_verified} 台已验证 · 1 台失败 · {remaining} 台未发布";
        var next = remaining > 0 ? $"从 {_servers[_attempted].DisplayName} 起 {remaining} 台未发布，" : "";
        Log.AddProgressItem(Sanitize(new(0, "后续处理", next + "MES 版本未更新", ProgressState.Stopped)));
    }
}
