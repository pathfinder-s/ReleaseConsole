using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace PlantUMESReleaseConsole;

public sealed class LogTimeRangeRequest
{
    public LogTimeRangeRequest(IReadOnlyList<RemoteServerConfig> servers, DateTime timePoint, TimeSpan beforeAfterRange)
    {
        Servers = servers;
        TimePoint = timePoint;
        BeforeAfterRange = beforeAfterRange;
        StartTime = timePoint.Subtract(beforeAfterRange);
        var requestedEnd = timePoint.Add(beforeAfterRange);
        EndTime = requestedEnd > DateTime.Now ? DateTime.Now : requestedEnd;
    }

    public IReadOnlyList<RemoteServerConfig> Servers { get; }
    public DateTime TimePoint { get; }
    public TimeSpan BeforeAfterRange { get; }
    public DateTime StartTime { get; }
    public DateTime EndTime { get; }
}

public sealed class LogFileCandidate
{
    public LogFileCandidate(string serverName, string remotePath, long size, DateTime lastWriteTime, DateTime? firstLogTime, DateTime? lastLogTime)
    {
        ServerName = serverName;
        RemotePath = remotePath;
        FileName = Path.GetFileName(remotePath);
        Size = size;
        LastWriteTime = lastWriteTime;
        FirstLogTime = firstLogTime;
        LastLogTime = lastLogTime;
    }

    public string ServerName { get; }
    public string RemotePath { get; }
    public string FileName { get; }
    public long Size { get; }
    public DateTime LastWriteTime { get; }
    public DateTime? FirstLogTime { get; }
    public DateTime? LastLogTime { get; }
    public string LocalPath { get; private set; } = string.Empty;
    public bool IsDownloaded => !string.IsNullOrWhiteSpace(LocalPath) && File.Exists(LocalPath);

    public void MarkDownloaded(string localPath)
    {
        LocalPath = localPath;
    }
}

public sealed class LocalLogExtractionService
{
    private const int InitialProbeBytes = 32 * 1024;
    private const int RetryProbeBytes = 64 * 1024;
    private static readonly Regex LogTimeRegex = new Regex(@"TIME=\[(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(?:\.\d{1,3})?)\]", RegexOptions.Compiled);
    private static readonly Regex DatedMesLogRegex = new Regex(@"^meslog-(?<date>\d{4}-\d{2}-\d{2})(?:\.\d+)?\.log$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly ReleaseConfig _config;
    private readonly Action<string> _log;

    public LocalLogExtractionService(ReleaseConfig config, Action<string> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<IReadOnlyList<LogFileCandidate>> DiscoverCandidatesAsync(LogTimeRangeRequest request, CancellationToken token)
    {
        _config.LogExtraction.ApplyDefaults();
        var all = new List<LogFileCandidate>();
        _log($"[定位] 时间点 {request.TimePoint:yyyy-MM-dd HH:mm:ss}，前后 {request.BeforeAfterRange.TotalMinutes:F0} 分钟，最终范围 {request.StartTime:yyyy-MM-dd HH:mm:ss} - {request.EndTime:yyyy-MM-dd HH:mm:ss}");
        foreach (var server in request.Servers)
        {
            token.ThrowIfCancellationRequested();
            var serverCandidates = await DiscoverServerCandidatesAsync(server, request, token);
            all.AddRange(serverCandidates);
        }
        _log($"[定位] 候选文件合计 {all.Count} 个");
        return all;
    }

    public async Task DownloadCandidatesAsync(IReadOnlyList<LogFileCandidate> candidates, string cacheRoot, CancellationToken token)
    {
        foreach (var group in candidates.GroupBy(candidate => candidate.ServerName))
        {
            var server = _config.Remote.EffectiveServers().FirstOrDefault(item => item.DisplayName == group.Key);
            if (server == null)
            {
                _log($"[下载] 跳过 {group.Key}，未找到服务器配置");
                continue;
            }

            await DownloadServerCandidatesAsync(server, group.ToList(), cacheRoot, token);
        }
    }

    public IReadOnlyList<LogSearchHit> SearchDownloaded(IReadOnlyList<LogFileCandidate> candidates, string keyword, int maxResultsPerServer)
    {
        if (string.IsNullOrWhiteSpace(keyword)) throw new ArgumentException("关键字不能为空", nameof(keyword));
        var results = new List<LogSearchHit>();
        foreach (var group in candidates.Where(candidate => candidate.IsDownloaded).GroupBy(candidate => candidate.ServerName))
        {
            var count = 0;
            foreach (var candidate in group.OrderBy(candidate => candidate.FirstLogTime ?? DateTime.MaxValue).ThenBy(candidate => candidate.FileName))
            {
                if (count >= maxResultsPerServer) break;
                _log($"[本地检索] {candidate.ServerName} {candidate.FileName} 开始，大小 {FormatBytes(candidate.Size)}");
                var text = File.ReadAllText(candidate.LocalPath, Encoding.UTF8);
                var hits = MesLogParser.Search(text, candidate.RemotePath, keyword, maxResultsPerServer - count)
                    .Select(hit => new LogSearchHit(candidate.ServerName, candidate.RemotePath, hit.LineNumber, hit.LogTime, hit.Rid, hit.Svc, hit.MatchedContent, hit.Context))
                    .ToList();
                results.AddRange(hits);
                count += hits.Count;
                _log($"[本地检索] {candidate.ServerName} {candidate.FileName} 命中 {hits.Count} 条");
            }
        }
        _log($"[本地检索] 总命中 {results.Count} 条");
        return results;
    }

    public IReadOnlyList<RidLogExtractionResult> ExtractRidFromDownloaded(IReadOnlyList<LogSearchHit> selectedHits, IReadOnlyList<LogFileCandidate> candidates)
    {
        var results = new List<RidLogExtractionResult>();
        foreach (var hit in selectedHits.Where(hit => !string.IsNullOrWhiteSpace(hit.Rid)))
        {
            var candidate = candidates.FirstOrDefault(item =>
                item.ServerName == hit.ServerName
                && item.RemotePath == hit.FilePath
                && item.IsDownloaded);
            if (candidate == null)
            {
                _log($"[本地RID] 跳过 RID={hit.Rid}，未找到已下载文件 {hit.ServerName} {hit.FileName}");
                continue;
            }

            var text = File.ReadAllText(candidate.LocalPath, Encoding.UTF8);
            var extracted = MesLogParser.ExtractRid(text, candidate.RemotePath, hit.Rid);
            results.Add(new RidLogExtractionResult(hit.ServerName, candidate.RemotePath, hit.Rid, extracted.StartLine, extracted.EndLine, extracted.BoundaryIncomplete, extracted.Content));
            _log($"[本地RID] {hit.ServerName} {hit.FileName} RID={hit.Rid} 行 {extracted.StartLine}-{extracted.EndLine}，边界完整={(!extracted.BoundaryIncomplete)}");
        }
        return results;
    }

    public static bool IsLogFileNameRelevantForRange(string fileName, DateTime startTime, DateTime endTime)
    {
        if (fileName.Equals("meslog.log", StringComparison.OrdinalIgnoreCase))
        {
            return startTime.Date <= DateTime.Today && endTime.Date >= DateTime.Today;
        }

        var match = DatedMesLogRegex.Match(fileName);
        if (!match.Success && fileName.StartsWith("meslog-", StringComparison.OrdinalIgnoreCase)) return false;
        if (!match.Success) return true;
        return DateTime.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fileDate)
            && fileDate >= startTime.Date
            && fileDate <= endTime.Date;
    }

    private async Task<IReadOnlyList<LogFileCandidate>> DiscoverServerCandidatesAsync(RemoteServerConfig server, LogTimeRangeRequest request, CancellationToken token)
    {
        return await Task.Run(() =>
        {
            var candidates = new List<LogFileCandidate>();
            var logDir = _config.LogExtraction.RemoteLogDir(server.Server);
            _log($"[{server.DisplayName}] SFTP 连接，日志目录 {logDir}");
            using var client = new SftpClient(PasswordConnectionInfo(server.Ssh));
            client.Connect();
            token.ThrowIfCancellationRequested();
            var files = client.ListDirectory(logDir)
                .Where(file => !file.IsDirectory && !file.IsSymbolicLink && IsConfiguredLogFile(file.Name))
                .OrderBy(file => file.Name, StringComparer.Ordinal)
                .ToList();
            _log($"[{server.DisplayName}] list/stat 文件 {files.Count} 个");
            var dateFiltered = files
                .Where(file => IsLogFileNameRelevantForRange(file.Name, request.StartTime, request.EndTime))
                .ToList();
            _log($"[{server.DisplayName}] 文件名日期过滤后 {dateFiltered.Count} / {files.Count} 个，范围日期 {request.StartTime:yyyy-MM-dd} - {request.EndTime:yyyy-MM-dd}；当前文件 meslog.log 仅在范围包含今天时保留");

            var mtimeExcluded = 0;
            foreach (var file in dateFiltered)
            {
                token.ThrowIfCancellationRequested();
                if (file.LastWriteTime < request.StartTime)
                {
                    mtimeExcluded++;
                    continue;
                }

                var remotePath = CombineRemotePath(logDir, file.Name);
                var (first, last) = ReadBoundaryTimes(client, remotePath, file.Length, InitialProbeBytes, token);
                if (!first.HasValue || !last.HasValue)
                {
                    var retry = ReadBoundaryTimes(client, remotePath, file.Length, RetryProbeBytes, token);
                    first ??= retry.First;
                    last ??= retry.Last;
                }

                if (first.HasValue && first.Value > request.EndTime)
                {
                    _log($"[{server.DisplayName}] 时间排除 {file.Name}，first={first:yyyy-MM-dd HH:mm:ss.fff} > to");
                    continue;
                }
                if (last.HasValue && last.Value < request.StartTime)
                {
                    _log($"[{server.DisplayName}] 时间排除 {file.Name}，last={last:yyyy-MM-dd HH:mm:ss.fff} < from");
                    continue;
                }

                var candidate = new LogFileCandidate(server.DisplayName, remotePath, file.Length, file.LastWriteTime, first, last);
                candidates.Add(candidate);
                _log($"[{server.DisplayName}] 候选 {file.Name}，大小 {FormatBytes(file.Length)}，mtime={file.LastWriteTime:yyyy-MM-dd HH:mm:ss}，first={FormatTime(first)}，last={FormatTime(last)}");
            }

            client.Disconnect();
            if (mtimeExcluded > 0) _log($"[{server.DisplayName}] mtime 排除 {mtimeExcluded} 个文件");
            _log($"[{server.DisplayName}] 候选文件 {candidates.Count} 个");
            return (IReadOnlyList<LogFileCandidate>)candidates;
        }, CancellationToken.None);
    }

    private async Task DownloadServerCandidatesAsync(RemoteServerConfig server, IReadOnlyList<LogFileCandidate> candidates, string cacheRoot, CancellationToken token)
    {
        await Task.Run(() =>
        {
            if (candidates.Count == 0) return;
            using var client = new SftpClient(PasswordConnectionInfo(server.Ssh));
            client.Connect();
            token.ThrowIfCancellationRequested();
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                var localPath = CachePath(cacheRoot, candidate);
                Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
                if (IsValidCache(localPath, candidate))
                {
                    candidate.MarkDownloaded(localPath);
                    _log($"[下载] 复用缓存 {candidate.ServerName} {candidate.FileName} -> {localPath}");
                    continue;
                }

                _log($"[下载] {candidate.ServerName} {candidate.FileName}，大小 {FormatBytes(candidate.Size)} -> {localPath}");
                using var output = File.Create(localPath);
                client.DownloadFile(candidate.RemotePath, output);
                File.SetLastWriteTime(localPath, candidate.LastWriteTime);
                candidate.MarkDownloaded(localPath);
                _log($"[下载] 完成 {candidate.ServerName} {candidate.FileName}");
            }
            client.Disconnect();
        }, CancellationToken.None);
    }

    private (DateTime? First, DateTime? Last) ReadBoundaryTimes(SftpClient client, string remotePath, long size, int bytesToRead, CancellationToken token)
    {
        if (size <= 0) return (null, null);
        token.ThrowIfCancellationRequested();
        var count = (int)Math.Min(bytesToRead, size);
        using var stream = client.OpenRead(remotePath);
        var firstText = ReadChunk(stream, 0, count, token);
        var lastText = size <= count ? firstText : ReadChunk(stream, Math.Max(0, size - count), count, token);
        return (FirstTime(firstText), LastTime(lastText));
    }

    private static string ReadChunk(Stream stream, long offset, int count, CancellationToken token)
    {
        var buffer = new byte[count];
        stream.Seek(offset, SeekOrigin.Begin);
        var read = 0;
        while (read < count)
        {
            token.ThrowIfCancellationRequested();
            var current = stream.Read(buffer, read, count - read);
            if (current <= 0) break;
            read += current;
        }
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static DateTime? FirstTime(string text)
    {
        var matches = LogTimeRegex.Matches(text)
            .Cast<Match>()
            .Select(match => ParseLogTime(match.Groups["time"].Value))
            .Where(time => time.HasValue)
            .Select(time => time!.Value)
            .ToList();
        if (matches.Count == 0) return null;
        return matches[0];
    }

    private static DateTime? LastTime(string text)
    {
        var matches = LogTimeRegex.Matches(text)
            .Cast<Match>()
            .Select(match => ParseLogTime(match.Groups["time"].Value))
            .Where(time => time.HasValue)
            .Select(time => time!.Value)
            .ToList();
        if (matches.Count == 0) return null;
        return matches[^1];
    }

    private bool IsConfiguredLogFile(string fileName)
    {
        return _config.LogExtraction.FilePatterns.Any(pattern => WildcardMatch(fileName, pattern));
    }

    private static bool WildcardMatch(string value, string pattern)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$";
        return Regex.IsMatch(value, regex, RegexOptions.IgnoreCase);
    }

    private static DateTime? ParseLogTime(string value)
    {
        var formats = new[] { "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss" };
        return DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result)
            ? result
            : null;
    }

    private static ConnectionInfo PasswordConnectionInfo(SshConfig ssh)
    {
        return new ConnectionInfo(ssh.Host, ssh.Port, ssh.Username,
            new PasswordAuthenticationMethod(ssh.Username, ssh.Password))
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    private static string CombineRemotePath(string dir, string fileName)
    {
        return dir.TrimEnd('/') + "/" + fileName;
    }

    private static string CachePath(string cacheRoot, LogFileCandidate candidate)
    {
        var name = SafeFileName(candidate.RemotePath.Trim('/').Replace('/', '_'));
        return Path.Combine(cacheRoot, SafeFileName(candidate.ServerName), name);
    }

    private static bool IsValidCache(string localPath, LogFileCandidate candidate)
    {
        if (!File.Exists(localPath)) return false;
        var file = new FileInfo(localPath);
        if (file.Length != candidate.Size) return false;
        return Math.Abs((file.LastWriteTime - candidate.LastWriteTime).TotalSeconds) <= 2;
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }

    private static string FormatTime(DateTime? time)
    {
        return time.HasValue ? time.Value.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) : "未识别";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024d / 1024d / 1024d).ToString("F2", CultureInfo.InvariantCulture) + " GB";
        if (bytes >= 1024L * 1024) return (bytes / 1024d / 1024d).ToString("F2", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1024L) return (bytes / 1024d).ToString("F2", CultureInfo.InvariantCulture) + " KB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}
