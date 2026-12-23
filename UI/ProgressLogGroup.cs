using System.Collections.Concurrent;

namespace PlantUMESReleaseConsole;

// 后台只投递进度。UI 线程按操作顺序合并同一行的阶段变化，保留时间戳和选区。
internal abstract class ProgressLogGroup(ReleaseLog log, LogStep heading)
{
    private readonly ConcurrentQueue<ProgressItem> _pending = new();
    // 前后端并行，先开始的任务可能最后结束。每次操作独立保存序号与日志行的对应关系。
    private readonly Dictionary<int, LogEntry> _rows = new();
    protected IEnumerable<LogEntry> Rows => _rows.Values;
    protected ReleaseLog Log { get; } = log;
    protected LogStep Heading { get; } = heading;
    public LogEntry? Current { get; private set; }

    public void Report(ProgressItem item) => _pending.Enqueue(item);

    public string? Drain()
    {
        string? status = null;
        while (_pending.TryDequeue(out var progress)) status = Update(progress);
        return status;
    }

    protected ProgressItem Sanitize(ProgressItem progress) => progress with
    {
        Name = Log.Redact(progress.Name.ReplaceLineEndings(" ")),
        Message = Log.Redact(progress.Message.ReplaceLineEndings(" "))
    };

    private string Update(ProgressItem progress)
    {
        var item = Sanitize(progress);
        if (_rows.TryGetValue(item.Index, out var row))
        {
            row.Progress = item;
        }
        else
        {
            row = Log.AddProgressItem(item);
            _rows.Add(item.Index, row);
        }
        Current = row;
        return OnProgress(item);
    }

    public void Finish(ProgressState state, string? reason = null)
    {
        Drain();
        if (Current?.Progress is { State: ProgressState.Running or ProgressState.Paused } item)
        {
            var text = reason ?? (state == ProgressState.Stopped ? "已停止" : "");
            text = Log.Redact(text);
            var prefix = $"[{item.Name}] ";
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = text[prefix.Length..];
            Update(item with { Message = text, State = state });
        }
        else if (reason != null)
        {
            // 前置校验失败时还没有可更新的行。并行编译已经标记的异常无需重复追加。
            var message = Log.Redact(reason.ReplaceLineEndings(" "));
            if (!Rows.Any(row => row.Progress?.State == ProgressState.Failed && row.DisplayMessage == message))
                Log.Error(reason);
        }
        OnFinished(state);
    }

    protected abstract string OnProgress(ProgressItem item);
    protected abstract void OnFinished(ProgressState state);
}
