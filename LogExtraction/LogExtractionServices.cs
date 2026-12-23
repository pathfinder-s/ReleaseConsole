using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PlantUMESReleaseConsole;

public sealed class LogSearchRequest
{
    public const int MaxAllowedResultsPerServer = 100;
    public static readonly TimeSpan MaxAllowedTimeRange = TimeSpan.FromDays(1);

    public LogSearchRequest(IReadOnlyList<RemoteServerConfig> servers, string keyword, DateTime startTime, DateTime endTime, int maxResultsPerServer)
    {
        if (endTime < startTime) throw new ArgumentException("结束时间不能早于开始时间", nameof(endTime));
        if (endTime - startTime > MaxAllowedTimeRange) throw new ArgumentOutOfRangeException(nameof(endTime), "日志查询时间范围不能超过 24 小时");
        if (maxResultsPerServer < 1 || maxResultsPerServer > MaxAllowedResultsPerServer)
        {
            throw new ArgumentOutOfRangeException(nameof(maxResultsPerServer), "单台服务器最大命中数必须在 1 到 100 之间");
        }

        Servers = servers;
        Keyword = keyword;
        StartTime = startTime;
        EndTime = endTime;
        MaxResultsPerServer = maxResultsPerServer;
    }

    public IReadOnlyList<RemoteServerConfig> Servers { get; }
    public string Keyword { get; }
    public DateTime StartTime { get; }
    public DateTime EndTime { get; }
    public int MaxResultsPerServer { get; }
}

public sealed class LogSearchHit
{
    public LogSearchHit(string serverName, string filePath, int lineNumber, string logTime, string rid, string svc, string matchedContent, string context)
    {
        ServerName = serverName;
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        LineNumber = lineNumber;
        LogTime = logTime;
        Rid = rid;
        Svc = svc;
        MatchedContent = matchedContent;
        Context = context;
    }

    public string ServerName { get; }
    public string FilePath { get; }
    public string FileName { get; }
    public int LineNumber { get; }
    public string LogTime { get; }
    public string Rid { get; }
    public string Svc { get; }
    public string MatchedContent { get; }
    public string Context { get; }
}

public sealed class LogServerFailure
{
    public LogServerFailure(string serverName, string operation, string error)
    {
        ServerName = serverName;
        Operation = operation;
        Error = error;
    }

    public string ServerName { get; }
    public string Operation { get; }
    public string Error { get; }
}

public sealed class LogSearchResult
{
    public LogSearchResult(IReadOnlyList<LogSearchHit> hits, IReadOnlyList<LogServerFailure> failures)
    {
        Hits = hits;
        Failures = failures;
    }

    public IReadOnlyList<LogSearchHit> Hits { get; }
    public IReadOnlyList<LogServerFailure> Failures { get; }
}

public sealed class RidLogExtractionResult
{
    public RidLogExtractionResult(string serverName, string filePath, string rid, int startLine, int endLine, bool boundaryIncomplete, string content)
    {
        ServerName = serverName;
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        Rid = rid;
        StartLine = startLine;
        EndLine = endLine;
        BoundaryIncomplete = boundaryIncomplete;
        Content = content;
    }

    public string ServerName { get; }
    public string FilePath { get; }
    public string FileName { get; }
    public string Rid { get; }
    public int StartLine { get; }
    public int EndLine { get; }
    public bool BoundaryIncomplete { get; }
    public string Content { get; }
}

public sealed class RidLogExtractionBatch
{
    public RidLogExtractionBatch(IReadOnlyList<RidLogExtractionResult> Results, IReadOnlyList<LogServerFailure> Failures)
    {
        this.Results = Results;
        this.Failures = Failures;
    }

    public IReadOnlyList<RidLogExtractionResult> Results { get; }
    public IReadOnlyList<LogServerFailure> Failures { get; }
}

public sealed class SavedLogFragment
{
    public SavedLogFragment(string path, int itemCount)
    {
        Path = path;
        ItemCount = itemCount;
    }

    public string Path { get; }
    public int ItemCount { get; }
}

public static class LogExtractionFormatter
{
    public static string FormatHitsAsMesLog(IReadOnlyList<LogSearchHit> hits)
    {
        return JoinMesLogSections(hits.Select(hit => hit.Context));
    }

    public static string FormatRidResultsAsMesLog(IReadOnlyList<RidLogExtractionResult> results)
    {
        return JoinMesLogSections(results.Select(result => result.Content));
    }

    private static string JoinMesLogSections(IEnumerable<string> sections)
    {
        return string.Join(Environment.NewLine + Environment.NewLine, sections.Where(section => !string.IsNullOrWhiteSpace(section)));
    }
}

public sealed class MesLogRecord
{
    public MesLogRecord(string filePath, int lineNumber, string headerLine, IReadOnlyList<string> lines)
    {
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        LineNumber = lineNumber;
        HeaderLine = headerLine;
        Lines = lines;
        Content = string.Join(Environment.NewLine, lines);
        Fields = MesLogParser.ParseFields(headerLine);
        Kind = ParseKind(headerLine);
        Rid = Field("RID");
        LogTime = Field("TIME");
        Svc = Field("SVC");
        BeginEnd = Field("BEGIN_END");
    }

    public string FilePath { get; }
    public string FileName { get; }
    public int LineNumber { get; }
    public string HeaderLine { get; }
    public IReadOnlyList<string> Lines { get; }
    public string Content { get; }
    public IReadOnlyDictionary<string, string> Fields { get; }
    public string Kind { get; }
    public string Rid { get; }
    public string LogTime { get; }
    public string Svc { get; }
    public string BeginEnd { get; }

    public bool IsServiceBegin => Kind.Equals("SERVICE", StringComparison.OrdinalIgnoreCase)
        && BeginEnd.Equals("BEGIN", StringComparison.OrdinalIgnoreCase);

    public bool IsServiceEnd => Kind.Equals("SERVICE", StringComparison.OrdinalIgnoreCase)
        && BeginEnd.Equals("END", StringComparison.OrdinalIgnoreCase);

    public string FirstMatchingLine(string keyword)
    {
        foreach (var line in Lines)
        {
            if (line.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return line.Trim();
        }
        return HeaderLine.Trim();
    }

    private string Field(string key)
    {
        return Fields.TryGetValue(key, out var value) ? value : string.Empty;
    }

    private static string ParseKind(string headerLine)
    {
        var match = Regex.Match(headerLine, @"^\[(?<kind>[A-Z_]+)\]");
        return match.Success ? match.Groups["kind"].Value : string.Empty;
    }
}

public static class MesLogParser
{
    private static readonly Regex HeaderRegex = new Regex(@"^\[(SERVICE|SQL|SYSTEM|[A-Z_]+)\]", RegexOptions.Compiled);
    private static readonly Regex FieldRegex = new Regex(@"(?<key>[A-Za-z0-9_-]+)=\[(?<value>[^\]]*)\]", RegexOptions.Compiled);

    public static IReadOnlyList<MesLogRecord> ParseRecords(string text, string filePath)
    {
        var records = new List<MesLogRecord>();
        var currentLines = new List<string>();
        var currentStartLine = 0;
        var currentHeader = string.Empty;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (IsHeaderLine(line))
            {
                AddCurrentRecord(records, filePath, currentStartLine, currentHeader, currentLines);
                currentLines = new List<string>();
                currentStartLine = i + 1;
                currentHeader = line;
            }

            if (currentStartLine > 0) currentLines.Add(line);
        }

        AddCurrentRecord(records, filePath, currentStartLine, currentHeader, currentLines);
        return records;
    }

    public static IReadOnlyList<LogSearchHit> Search(string text, string filePath, string keyword, int maxResults)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return Array.Empty<LogSearchHit>();
        var hits = new List<LogSearchHit>();
        foreach (var record in ParseRecords(text, filePath))
        {
            if (!record.Content.Contains(keyword, StringComparison.OrdinalIgnoreCase)) continue;
            hits.Add(new LogSearchHit(string.Empty, filePath, record.LineNumber, record.LogTime, record.Rid, record.Svc, record.FirstMatchingLine(keyword), record.Content));
            if (hits.Count >= maxResults) break;
        }
        return hits;
    }

    public static RidLogExtractionResult ExtractRid(string text, string filePath, string rid)
    {
        var records = ParseRecords(text, filePath).Where(record => record.Rid == rid).ToList();
        if (records.Count == 0)
        {
            return new RidLogExtractionResult(string.Empty, filePath, rid, 0, 0, true, string.Empty);
        }

        var begin = records.FindIndex(record => record.IsServiceBegin);
        var end = records.FindLastIndex(record => record.IsServiceEnd);
        var boundaryIncomplete = begin < 0 || end < 0 || begin > end;
        var selected = boundaryIncomplete ? records : records.Skip(begin).Take(end - begin + 1).ToList();
        var content = string.Join(Environment.NewLine + Environment.NewLine, selected.Select(record => record.Content));
        return new RidLogExtractionResult(
            string.Empty,
            filePath,
            rid,
            selected.First().LineNumber,
            selected.Last().LineNumber,
            boundaryIncomplete,
            content);
    }

    public static IReadOnlyList<MesLogRecord> ParseMarkedRecords(string text)
    {
        var records = new List<MesLogRecord>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var filePath = string.Empty;
        var lineNumber = 0;
        var block = new List<string>();

        foreach (var line in lines)
        {
            if (line.StartsWith("__LOG_FILE__=", StringComparison.Ordinal))
            {
                AddMarkedRecord(records, filePath, lineNumber, block);
                filePath = line.Substring("__LOG_FILE__=".Length).Trim();
                lineNumber = 0;
                block = new List<string>();
                continue;
            }
            if (line.StartsWith("__LOG_LINE__=", StringComparison.Ordinal))
            {
                int.TryParse(line.Substring("__LOG_LINE__=".Length).Trim(), out lineNumber);
                continue;
            }
            if (line == "__END_LOG_RECORD__")
            {
                AddMarkedRecord(records, filePath, lineNumber, block);
                filePath = string.Empty;
                lineNumber = 0;
                block = new List<string>();
                continue;
            }
            if (!string.IsNullOrEmpty(filePath)) block.Add(line);
        }

        AddMarkedRecord(records, filePath, lineNumber, block);
        return records;
    }

    public static RidLogExtractionResult ExtractRidFromRecords(IReadOnlyList<MesLogRecord> records, string serverName, string rid)
    {
        var matching = records.Where(record => record.Rid == rid).ToList();
        if (matching.Count == 0)
        {
            return new RidLogExtractionResult(serverName, string.Empty, rid, 0, 0, true, string.Empty);
        }

        var begin = matching.FindIndex(record => record.IsServiceBegin);
        var end = matching.FindLastIndex(record => record.IsServiceEnd);
        var boundaryIncomplete = begin < 0 || end < 0 || begin > end;
        var selected = boundaryIncomplete ? matching : matching.Skip(begin).Take(end - begin + 1).ToList();
        var content = string.Join(Environment.NewLine + Environment.NewLine, selected.Select(record => record.Content));
        return new RidLogExtractionResult(
            serverName,
            selected[0].FilePath,
            rid,
            selected[0].LineNumber,
            selected[^1].LineNumber,
            boundaryIncomplete,
            content);
    }

    internal static IReadOnlyDictionary<string, string> ParseFields(string headerLine)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in FieldRegex.Matches(headerLine))
        {
            fields[match.Groups["key"].Value] = match.Groups["value"].Value;
        }
        return fields;
    }

    private static bool IsHeaderLine(string line)
    {
        return HeaderRegex.IsMatch(line);
    }

    private static void AddCurrentRecord(List<MesLogRecord> records, string filePath, int lineNumber, string header, List<string> lines)
    {
        if (lineNumber <= 0 || lines.Count == 0) return;
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0) return;
        records.Add(new MesLogRecord(filePath, lineNumber, header, lines));
    }

    private static void AddMarkedRecord(List<MesLogRecord> records, string filePath, int lineNumber, List<string> lines)
    {
        if (string.IsNullOrWhiteSpace(filePath) || lineNumber <= 0 || lines.Count == 0) return;
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0) return;
        records.Add(new MesLogRecord(filePath, lineNumber, lines[0], lines.ToList()));
    }
}

public static class LogExtractionCommandBuilder
{
    private const string RidListSeparator = "\n";

    public static string BuildSearchCommand(LogExtractionConfig config, ServerConfig server, string keyword, DateTime startTime, DateTime endTime, int maxResults)
    {
        config.ApplyDefaults();
        var logDir = config.RemoteLogDir(server);
        var start = startTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var end = endTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var names = string.Join(" -o ", BuildFilePatterns(config, startTime, endTime).Select(pattern => "-name " + ShellSingleQuote(pattern)));
        var escapedKeyword = ShellSingleQuote(keyword);
        var awkScript =
            "BEGIN{kw=tolower(kw)} " +
            "function headerTime(line){if(match(line,/TIME=\\[[^]]+\\]/)){return substr(line,RSTART+6,RLENGTH-7)} return \"\"} " +
            "function emit(){if(started && headerInRange && matched){printf \"__LOG_FILE__=%s\\n__LOG_LINE__=%d\\n%s__END_LOG_RECORD__\\n\",FILENAME,startLine,block; count++; if(count>=max) exit}} " +
            "/^\\[(SERVICE|SQL|SYSTEM|[A-Z_]+)\\]/{emit(); header=$0; startLine=FNR; t=headerTime(header); if(t!=\"\" && t>to) nextfile; headerInRange=(t==\"\" || t>=from); started=1; matched=(headerInRange && index(tolower($0),kw)>0); block=headerInRange ? $0 ORS : \"\"; next} " +
            "started && headerInRange{if(!matched && index(tolower($0),kw)>0) matched=1; block=block $0 ORS} END{emit()}";

        var command = string.Format(
            CultureInfo.InvariantCulture,
            "cd {0} && find . -maxdepth 1 -type f \\( {1} \\) -newermt {3} -print0 | sort -zV | xargs -0 -r awk -v from={3} -v to={4} -v kw={2} -v max={5} {6}",
            ShellSingleQuote(logDir),
            names,
            escapedKeyword,
            ShellSingleQuote(start),
            ShellSingleQuote(end),
            Math.Max(1, maxResults).ToString(CultureInfo.InvariantCulture),
            ShellSingleQuote(awkScript));
        return ApplyResourceControls(command);
    }

    public static string BuildRidCommand(LogExtractionConfig config, ServerConfig server, string rid, DateTime startTime, DateTime endTime, int maxLines)
    {
        return BuildRidCommand(config, server, new[] { rid }, startTime, endTime, maxLines);
    }

    public static string BuildRidCommand(LogExtractionConfig config, ServerConfig server, IReadOnlyCollection<string> rids, DateTime startTime, DateTime endTime, int maxLines)
    {
        config.ApplyDefaults();
        var ridList = rids.Where(rid => !string.IsNullOrWhiteSpace(rid)).Distinct(StringComparer.Ordinal).ToList();
        if (ridList.Count == 0) throw new ArgumentException("至少需要一个 RID", nameof(rids));
        var effectiveRange = NarrowRidTimeRange(ridList, startTime, endTime);
        return BuildAwkCommand(config, server, effectiveRange.Start, effectiveRange.End,
            "-v rids=" + ShellSingleQuote(string.Join(RidListSeparator, ridList)) + " -v max=" + Math.Max(1, maxLines).ToString(CultureInfo.InvariantCulture),
            "BEGIN{split(rids,ridList,\"\\n\"); for(i in ridList){if(ridList[i]!=\"\") wanted[ridList[i]]=1}} " +
            "function headerTime(line){if(match(line,/TIME=\\[[^]]+\\]/)){return substr(line,RSTART+6,RLENGTH-7)} return \"\"} " +
            "function headerRid(line){if(match(line,/RID=\\[[^]]+\\]/)){return substr(line,RSTART+5,RLENGTH-6)} return \"\"} " +
            "function emit(){if(started && collect){printf \"__LOG_FILE__=%s\\n__LOG_LINE__=%d\\n%s__END_LOG_RECORD__\\n\",FILENAME,start,block; emitted+=blockLines; if(emitted>=max) exit}} " +
            "/^\\[(SERVICE|SQL|SYSTEM|[A-Z_]+)\\]/{emit(); start=FNR; started=1; t=headerTime($0); if(t!=\"\" && t>to) nextfile; rid=headerRid($0); collect=((t==\"\" || t>=from) && (rid in wanted)); block=collect ? $0 ORS : \"\"; blockLines=collect ? 1 : 0; next} " +
            "started && collect{block=block $0 ORS; blockLines++} END{emit()}");
    }

    private static string BuildAwkCommand(LogExtractionConfig config, ServerConfig server, DateTime startTime, DateTime endTime, string awkVariables, string awkScript)
    {
        var logDir = config.RemoteLogDir(server);
        var start = startTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var end = endTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var names = string.Join(" -o ", BuildFilePatterns(config, startTime, endTime).Select(pattern => "-name " + ShellSingleQuote(pattern)));
        var command = string.Format(CultureInfo.InvariantCulture,
            "cd {0} && find . -maxdepth 1 -type f \\( {1} \\) -newermt {2} -print0 | sort -zV | xargs -0 -r awk -v from={2} -v to={3} {4} {5}",
            ShellSingleQuote(logDir),
            names,
            ShellSingleQuote(start),
            ShellSingleQuote(end),
            awkVariables,
            ShellSingleQuote(awkScript));
        return ApplyResourceControls(command);
    }

    private static (DateTime Start, DateTime End) NarrowRidTimeRange(IReadOnlyCollection<string> rids, DateTime fallbackStart, DateTime fallbackEnd)
    {
        var times = rids
            .Select(ParseRidTime)
            .Where(time => time.HasValue)
            .Select(time => time!.Value)
            .ToList();
        if (times.Count == 0) return (fallbackStart, fallbackEnd);
        return (times.Min().AddMinutes(-5), times.Max().AddMinutes(30));
    }

    private static DateTime? ParseRidTime(string rid)
    {
        if (rid.Length < 14) return null;
        return DateTime.TryParseExact(rid.Substring(0, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : null;
    }

    private static IReadOnlyList<string> BuildFilePatterns(LogExtractionConfig config, DateTime startTime, DateTime endTime)
    {
        if (!UsesDefaultMesLogPatterns(config.FilePatterns)) return config.FilePatterns;

        var startDate = startTime.Date;
        var endDate = endTime.Date;
        if (endDate < startDate) (startDate, endDate) = (endDate, startDate);
        var patterns = new List<string>();
        if (DateTime.Today >= startDate && DateTime.Today <= endDate)
        {
            patterns.Add("meslog.log");
        }

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            var day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            patterns.Add("meslog-" + day + ".log");
            patterns.Add("meslog-" + day + ".*.log");
        }

        return patterns.Distinct(StringComparer.Ordinal).ToList();
    }

    private static bool UsesDefaultMesLogPatterns(IReadOnlyCollection<string> patterns)
    {
        return patterns.Count == 2
            && patterns.Contains("meslog.log")
            && patterns.Contains("meslog-*.log");
    }

    public static string ShellSingleQuote(string value)
    {
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    private static string ApplyResourceControls(string command)
    {
        var script = new StringBuilder();
        script.AppendLine("script=$(mktemp /tmp/plantu_release_console_log_scan.XXXXXX) || exit 1");
        script.AppendLine("trap 'rm -f \"$script\"' EXIT HUP INT TERM");
        script.AppendLine("cat >\"$script\" <<'__PLANTU_LOG_SCAN__'");
        script.AppendLine(command);
        script.AppendLine("__PLANTU_LOG_SCAN__");
        script.AppendLine("lock=/tmp/plantu_release_console_log_scan.lock");
        script.AppendLine("if command -v flock >/dev/null 2>&1; then");
        script.AppendLine("  if command -v ionice >/dev/null 2>&1; then");
        script.AppendLine("    if command -v timeout >/dev/null 2>&1; then flock \"$lock\" nice -n 19 ionice -c2 -n7 timeout 60s sh \"$script\"; else flock \"$lock\" nice -n 19 ionice -c2 -n7 sh \"$script\"; fi");
        script.AppendLine("  else");
        script.AppendLine("    if command -v timeout >/dev/null 2>&1; then flock \"$lock\" nice -n 19 timeout 60s sh \"$script\"; else flock \"$lock\" nice -n 19 sh \"$script\"; fi");
        script.AppendLine("  fi");
        script.AppendLine("else");
        script.AppendLine("  if command -v ionice >/dev/null 2>&1; then");
        script.AppendLine("    if command -v timeout >/dev/null 2>&1; then nice -n 19 ionice -c2 -n7 timeout 60s sh \"$script\"; else nice -n 19 ionice -c2 -n7 sh \"$script\"; fi");
        script.AppendLine("  else");
        script.AppendLine("    if command -v timeout >/dev/null 2>&1; then nice -n 19 timeout 60s sh \"$script\"; else nice -n 19 sh \"$script\"; fi");
        script.AppendLine("  fi");
        script.AppendLine("fi");
        return script.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}

public sealed class LogExtractionService
{
    private const int MaxConcurrentServers = 2;
    private readonly ReleaseConfig _config;
    private readonly Func<RemoteServerConfig, string, CancellationToken, Task<CommandResult>> _runRemoteCommand;
    private readonly Action<string> _log;

    public LogExtractionService(ReleaseConfig config, Func<RemoteServerConfig, string, CancellationToken, Task<CommandResult>> runRemoteCommand, Action<string> log)
    {
        _config = config;
        _runRemoteCommand = runRemoteCommand;
        _log = log;
    }

    public async Task<LogSearchResult> SearchAsync(LogSearchRequest request, CancellationToken token)
    {
        var totalElapsed = Stopwatch.StartNew();
        _log($"日志检索开始：服务器 {request.Servers.Count} 台，并发上限 {MaxConcurrentServers}，时间范围 {request.StartTime:yyyy-MM-dd HH:mm:ss} - {request.EndTime:yyyy-MM-dd HH:mm:ss}");
        var serverResults = await RunServerTasksAsync(request.Servers, server => SearchServerAsync(server, request, token), token);
        var hits = serverResults.SelectMany(result => result.Hits).ToList();
        var failures = serverResults.Where(result => result.Failure != null).Select(result => result.Failure!).ToList();
        totalElapsed.Stop();
        _log($"日志检索总耗时 {totalElapsed.Elapsed.TotalSeconds:F1}s，总命中 {hits.Count} 条，失败 {failures.Count} 台");
        return new LogSearchResult(hits, failures);
    }

    public async Task<RidLogExtractionBatch> ExtractRidAsync(IReadOnlyList<LogSearchHit> selectedHits, DateTime startTime, DateTime endTime, CancellationToken token)
    {
        var failures = new List<LogServerFailure>();
        var serverGroups = new List<RidServerRequest>();
        foreach (var group in selectedHits.Where(hit => !string.IsNullOrWhiteSpace(hit.Rid)).GroupBy(hit => hit.ServerName))
        {
            var server = _config.Remote.EffectiveServers().FirstOrDefault(item => item.DisplayName == group.Key);
            if (server == null)
            {
                failures.Add(new LogServerFailure(group.Key, "RID日志抽取", "未找到对应服务器配置"));
                continue;
            }
            var rids = group.Select(hit => hit.Rid).Where(rid => !string.IsNullOrWhiteSpace(rid)).Distinct(StringComparer.Ordinal).ToList();
            if (rids.Count > 0) serverGroups.Add(new RidServerRequest(server, rids));
        }

        var totalElapsed = Stopwatch.StartNew();
        var ridCount = serverGroups.Sum(group => group.Rids.Count);
        _log($"RID日志抽取开始：服务器 {serverGroups.Count} 台，RID {ridCount} 个，并发上限 {MaxConcurrentServers}，时间范围 {startTime:yyyy-MM-dd HH:mm:ss} - {endTime:yyyy-MM-dd HH:mm:ss}");
        var serverResults = await RunServerTasksAsync(serverGroups, group => ExtractRidFromServerAsync(group, startTime, endTime, token), token);
        var results = serverResults.SelectMany(result => result.Results).ToList();
        failures.AddRange(serverResults.Where(result => result.Failure != null).Select(result => result.Failure!));
        totalElapsed.Stop();
        _log($"RID日志抽取总耗时 {totalElapsed.Elapsed.TotalSeconds:F1}s，RID {ridCount} 个，成功结果 {results.Count} 个，失败 {failures.Count} 台");
        return new RidLogExtractionBatch(results, failures);
    }

    private async Task<ServerSearchResult> SearchServerAsync(RemoteServerConfig server, LogSearchRequest request, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            _log($"[{server.DisplayName}] 开始日志检索");
            var command = LogExtractionCommandBuilder.BuildSearchCommand(_config.LogExtraction, server.Server, request.Keyword, request.StartTime, request.EndTime, request.MaxResultsPerServer);
            var elapsed = Stopwatch.StartNew();
            var result = await _runRemoteCommand(server, command, token);
            elapsed.Stop();
            _log($"[{server.DisplayName}] remote search command elapsed {elapsed.Elapsed.TotalSeconds:F1}s");
            if (!result.Success) throw new InvalidOperationException($"ExitCode={result.ExitCode}");

            var parsed = MesLogParser.ParseMarkedRecords(result.Output)
                .Where(record => IsWithinLogTime(record, request.StartTime, request.EndTime))
                .Where(record => record.Content.Contains(request.Keyword, StringComparison.OrdinalIgnoreCase))
                .Take(request.MaxResultsPerServer)
                .Select(record => new LogSearchHit(server.DisplayName, record.FilePath, record.LineNumber, record.LogTime, record.Rid, record.Svc, record.FirstMatchingLine(request.Keyword), record.Content))
                .ToList();
            _log($"[{server.DisplayName}] 日志检索完成，命中 {parsed.Count} 条");
            return new ServerSearchResult(parsed, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[{server.DisplayName}] 日志检索失败: {ex.Message}");
            return new ServerSearchResult(Array.Empty<LogSearchHit>(), new LogServerFailure(server.DisplayName, "日志检索", ex.Message));
        }
    }

    private async Task<ServerRidResult> ExtractRidFromServerAsync(RidServerRequest request, DateTime startTime, DateTime endTime, CancellationToken token)
    {
        var server = request.Server;
        try
        {
            token.ThrowIfCancellationRequested();
            _log($"[{server.DisplayName}] 开始批量抽取 RID={string.Join(",", request.Rids)}");
            var command = LogExtractionCommandBuilder.BuildRidCommand(_config.LogExtraction, server.Server, request.Rids, startTime, endTime, 10000);
            var elapsed = Stopwatch.StartNew();
            var commandResult = await _runRemoteCommand(server, command, token);
            elapsed.Stop();
            _log($"[{server.DisplayName}] remote RID command elapsed {elapsed.Elapsed.TotalSeconds:F1}s，RID {request.Rids.Count} 个");
            if (!commandResult.Success) throw new InvalidOperationException($"ExitCode={commandResult.ExitCode}");

            var records = MesLogParser.ParseMarkedRecords(commandResult.Output);
            var results = request.Rids
                .Select(rid => MesLogParser.ExtractRidFromRecords(records, server.DisplayName, rid))
                .ToList();
            _log($"[{server.DisplayName}] 批量 RID 抽取完成，结果 {results.Count} 个");
            return new ServerRidResult(results, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log($"[{server.DisplayName}] 批量 RID 抽取失败: {ex.Message}");
            return new ServerRidResult(Array.Empty<RidLogExtractionResult>(), new LogServerFailure(server.DisplayName, "RID日志抽取", ex.Message));
        }
    }

    private static async Task<IReadOnlyList<T>> RunServerTasksAsync<TItem, T>(IReadOnlyList<TItem> items, Func<TItem, Task<T>> run, CancellationToken token)
    {
        using var semaphore = new SemaphoreSlim(Math.Min(MaxConcurrentServers, Math.Max(1, items.Count)));
        var tasks = items.Select(async item =>
        {
            await semaphore.WaitAsync(token);
            try
            {
                return await run(item);
            }
            finally
            {
                semaphore.Release();
            }
        }).ToArray();
        return await Task.WhenAll(tasks);
    }

    private static bool IsWithinLogTime(MesLogRecord record, DateTime startTime, DateTime endTime)
    {
        if (string.IsNullOrWhiteSpace(record.LogTime)) return true;
        return DateTime.TryParseExact(record.LogTime, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var logTime)
            ? logTime >= startTime && logTime <= endTime
            : true;
    }

    private sealed class ServerSearchResult
    {
        public ServerSearchResult(IReadOnlyList<LogSearchHit> hits, LogServerFailure? failure)
        {
            Hits = hits;
            Failure = failure;
        }

        public IReadOnlyList<LogSearchHit> Hits { get; }
        public LogServerFailure? Failure { get; }
    }

    private sealed class ServerRidResult
    {
        public ServerRidResult(IReadOnlyList<RidLogExtractionResult> results, LogServerFailure? failure)
        {
            Results = results;
            Failure = failure;
        }

        public IReadOnlyList<RidLogExtractionResult> Results { get; }
        public LogServerFailure? Failure { get; }
    }

    private sealed class RidServerRequest
    {
        public RidServerRequest(RemoteServerConfig server, IReadOnlyList<string> rids)
        {
            Server = server;
            Rids = rids;
        }

        public RemoteServerConfig Server { get; }
        public IReadOnlyList<string> Rids { get; }
    }
}
