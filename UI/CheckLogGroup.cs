namespace PlantUMESReleaseConsole;

internal sealed class CheckLogGroup : ProgressLogGroup
{
    private readonly int _total;
    private readonly string _unit;
    private int _passed;
    private int _failed;

    public CheckLogGroup(ReleaseLog log, string title, string icon, int total, bool servers)
        : base(log, log.BeginStep(title, icon, LogKind.CheckGroup))
    {
        _total = total;
        _unit = servers ? "台" : "项";
    }

    protected override string OnProgress(ProgressItem check)
    {
        if (check.Index > 0)
        {
            if (check.State == ProgressState.Passed) _passed++;
            if (check.State == ProgressState.Failed) _failed++;
        }
        UpdateHeading(ProgressState.Running);
        var position = check.Index > 0 ? $"第 {check.Index} / {_total} {_unit}　" : "";
        return $"{position}{check.Name} · {check.Message}";
    }

    protected override void OnFinished(ProgressState state)
    {
        UpdateHeading(state == ProgressState.Passed && _failed > 0 ? ProgressState.Failed : state);
    }

    private void UpdateHeading(ProgressState state)
    {
        var parts = new List<string>();
        var active = Current?.Progress;
        if (state == ProgressState.Stopped) parts.Add("已停止");
        if (state == ProgressState.Failed && _failed == 0) parts.Add("检查失败");
        if (_passed > 0) parts.Add($"{_passed} {_unit}通过");
        if (_failed > 0) parts.Add($"{_failed} {_unit}异常");
        if (active is { State: ProgressState.Running, Index: > 0 }) parts.Add($"1 {_unit}检查中");
        if (active is { Index: 0, State: ProgressState.Running }) parts.Add("正在检查数据库");
        var pending = _total - _passed - _failed - (active is { Index: > 0, State: ProgressState.Running or ProgressState.Stopped } ? 1 : 0);
        if (pending > 0)
        {
            var waiting = state is ProgressState.Stopped or ProgressState.Failed ? "未检查" : "待检查";
            parts.Add($"{pending} {_unit}{waiting}");
        }
        Heading.Status = string.Join("　", parts);
        Heading.State = state;
    }
}
