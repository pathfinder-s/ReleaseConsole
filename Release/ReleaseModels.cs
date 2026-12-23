using System;
using System.Collections.Generic;

namespace PlantUMESReleaseConsole;

internal sealed record ServiceStatusReport(int Active, IReadOnlyList<string> Issues);

internal enum ProgressState { Running, Passed, Failed, Stopped, Paused, Info, Skipped, Restored }

// 同一步骤内，相同序号更新同一行。0 用于检查数据库或显示发布范围，服务器从 1 开始。
internal sealed record ProgressItem(int Index, string Name, string Message = "", ProgressState State = ProgressState.Running);

public sealed class FrontendReplaceCandidate
{
    public FrontendReplaceCandidate(string sourcePath, string fileName, DateTime lastWriteTime, bool selected)
    {
        SourcePath = sourcePath;
        FileName = fileName;
        LastWriteTime = lastWriteTime;
        Selected = selected;
    }

    public string SourcePath { get; private set; }
    public string FileName { get; private set; }
    public DateTime LastWriteTime { get; private set; }
    public bool Selected { get; private set; }
}

public sealed class BackendJarCandidate
{
    public BackendJarCandidate(string sourcePath, string fileName, DateTime lastWriteTime, bool selected)
    {
        SourcePath = sourcePath;
        FileName = fileName;
        LastWriteTime = lastWriteTime;
        Selected = selected;
    }

    public string SourcePath { get; private set; }
    public string FileName { get; private set; }
    public DateTime LastWriteTime { get; private set; }
    public bool Selected { get; private set; }
}

public sealed class ReleaseFileSelectionResult
{
    public ReleaseFileSelectionResult(IReadOnlyList<string> clientFiles, IReadOnlyList<string> serverJars)
    {
        ClientFiles = clientFiles;
        ServerJars = serverJars;
    }

    public IReadOnlyList<string> ClientFiles { get; private set; }
    public IReadOnlyList<string> ServerJars { get; private set; }
}

public sealed class ExtraReleaseFiles
{
    public static readonly ExtraReleaseFiles Empty = new ExtraReleaseFiles(Array.Empty<string>(), Array.Empty<string>());

    public ExtraReleaseFiles(IReadOnlyList<string> frontendFiles, IReadOnlyList<string> backendJars)
    {
        FrontendFiles = frontendFiles;
        BackendJars = backendJars;
    }

    public IReadOnlyList<string> FrontendFiles { get; private set; }
    public IReadOnlyList<string> BackendJars { get; private set; }
}

public sealed class FrontendReplaceResult
{
    public FrontendReplaceResult(int replacedCount, int addedCount)
    {
        ReplacedCount = replacedCount;
        AddedCount = addedCount;
    }

    public int ReplacedCount { get; private set; }
    public int AddedCount { get; private set; }
    public int TotalCount { get { return ReplacedCount + AddedCount; } }

    public FrontendReplaceResult Add(FrontendReplaceResult other)
    {
        return new FrontendReplaceResult(ReplacedCount + other.ReplacedCount, AddedCount + other.AddedCount);
    }
}
