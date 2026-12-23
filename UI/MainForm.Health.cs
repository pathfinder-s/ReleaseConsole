namespace PlantUMESReleaseConsole;

partial class MainForm
{
    private async Task RunHealthChecksAsync(IReadOnlyList<HealthTarget> targets)
    {
        if (_workspace == null || targets.Count == 0 || !_operationGate.TryEnter()) return;
        using var source = new CancellationTokenSource();
        try
        {
            _health.Start(targets, source);
            UpdateActions();
            await HealthChecks.RunAsync(targets, HealthChecks.CheckAsync, _health.Report, source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            // 已返回的结果保留，未完成的目标不沿用旧状态。
        }
        finally
        {
            _operationGate.Exit();
            _health.Finish();
            UpdateActions();
        }
    }
}
