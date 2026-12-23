using System.Collections.Concurrent;
using System.Text;

namespace PlantUMESReleaseConsole;

internal enum LogChannel { Summary, Frontend, Backend }

internal enum LogKind { Message, Preparation, CheckGroup, ProgressItem, Error }

// 每次执行都创建独立的步骤。只有 UI 线程会更新和读取状态。
internal sealed class LogStep(string icon)
{
    public string Icon { get; } = icon;
    public string Status { get; set; } = "进行中";
    public ProgressState State { get; set; } = ProgressState.Running;
}

internal sealed record LogEntry(DateTime Time, LogChannel Channel, string Message,
    LogKind Kind = LogKind.Message, string Label = "", LogStep? Step = null)
{
    public ProgressItem? Progress { get; set; }
    public string DisplayMessage => Progress?.Message ?? Message;
    public string Line => Label.Length == 0 ? DisplayMessage : DisplayMessage.Length == 0 ? Label : $"{Label}　{DisplayMessage}";
    public override string ToString() => $"[{Time:HH:mm:ss}] {Line}" + (Step == null ? "" : $"　{Step.Status}");
}

// 每次激活配置时创建独立的记录器。即使旧任务稍后才输出，也只能写入原环境。
internal sealed class ReleaseLog
{
    private readonly string? _directory;
    private readonly string[] _credentials;
    private readonly object _fileLock = new();
    private readonly ConcurrentQueue<LogEntry> _pending = new();
    private bool _writeFailureReported;

    public ReleaseLog(string? directory, ReleaseConfig? config = null)
    {
        _directory = directory;
        _credentials = config == null ? [] : config.Remote.EffectiveServers()
            .SelectMany(server => new[] { server.Ssh.Username, server.Ssh.Password })
            .Append(config.Database.Username)
            .Append(config.Database.Password)
            .Append(config.Database.LegacyOracleUrl)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(value => value.Length)
            .ToArray();
    }

    // 驱动或命令行的异常可能回显认证信息。界面、剪贴板和磁盘使用同一份处理结果。
    public string Redact(string message)
    {
        foreach (var value in _credentials) message = message.Replace(value, "******", StringComparison.Ordinal);
        return message;
    }

    public void Summary(string text) => Write(LogChannel.Summary, text);
    public void Detail(string text) => Write(LogChannel.Summary, text, display: false);
    public void Frontend(string text) => Write(LogChannel.Frontend, text);
    public void Backend(string text) => Write(LogChannel.Backend, text);
    public void Preparation(string environment) => Write(LogChannel.Summary, environment, LogKind.Preparation, "发布准备");
    public void Error(string message) => Write(LogChannel.Summary, message, LogKind.Error);

    public LogStep BeginStep(string title, string icon, LogKind kind = LogKind.Message)
    {
        var step = new LogStep(icon);
        Write(LogChannel.Summary, title, kind, step: step);
        return step;
    }

    public LogEntry AddProgressItem(ProgressItem item)
    {
        var entry = new LogEntry(DateTime.Now, LogChannel.Summary, "", LogKind.ProgressItem, item.Name) { Progress = item };
        _pending.Enqueue(entry);
        return entry;
    }

    public bool HasPending => !_pending.IsEmpty;

    public IEnumerable<LogEntry> Drain(int limit = 500)
    {
        while (limit-- > 0 && _pending.TryDequeue(out var entry)) yield return entry;
    }

    private void EnqueueLines(LogEntry entry)
    {
        if (!entry.Message.AsSpan().ContainsAny('\r', '\n'))
        {
            _pending.Enqueue(entry);
            return;
        }
        foreach (var line in entry.Message.ReplaceLineEndings("\n").Split('\n'))
            _pending.Enqueue(entry with { Message = line });
    }

    private void Write(LogChannel channel, string message, LogKind kind = LogKind.Message,
        string label = "", LogStep? step = null, bool display = true)
    {
        lock (_fileLock)
        {
            message = Redact(message);
            var entry = new LogEntry(DateTime.Now, channel, message, kind, label, step);
            if (display) EnqueueLines(entry);
            if (_directory == null) return;
            try
            {
                var line = channel == LogChannel.Frontend ? message : $"[{entry.Time:HH:mm:ss}] {entry.Line}";
                var suffix = $"_{entry.Time:yyyyMMdd}.log";
                Directory.CreateDirectory(_directory);
                Append("release" + suffix, line);
                if (channel == LogChannel.Frontend) Append("build_frontend" + suffix, line);
                if (channel == LogChannel.Backend) Append("build_backend" + suffix, line);
                _writeFailureReported = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_writeFailureReported) return;
                _pending.Enqueue(new LogEntry(DateTime.Now, LogChannel.Summary,
                    "写入日志失败，请检查日志目录的权限和剩余空间。", LogKind.Error));
                _writeFailureReported = true;
            }
        }
    }

    private void Append(string name, string line)
    {
        File.AppendAllText(Path.Combine(_directory!, name), line + Environment.NewLine, Encoding.UTF8);
    }
}
