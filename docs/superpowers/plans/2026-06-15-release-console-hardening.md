# Release Console Hardening Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remove committed SSH secrets, make remote cancellation real, preserve rolled-log ordering, and prevent concurrent release actions from racing each other.

**Architecture:** Keep the tracked config secret-free by loading `Config/release.config` as the committed baseline and optionally overlaying a sibling `Config/release.local.config` for machine-local SSH values. Factor SSH/SCP cancellation into a reusable helper used by `ReleasePipeline`, switch remote log enumeration to version-aware sorting, and gate WinForms actions behind a small `UiOperationGate` that also drives button enabled state.

**Tech Stack:** C# / .NET 8 WinForms, SSH.NET 2025.0.0, existing `tests/LogExtractionTests` console harness.

---

## File Map

- Modify: `Configuration/ReleaseConfig.cs` - load committed config plus optional local SSH override.
- Modify: `Config/release.config` - remove live credentials and keep placeholders only.
- Modify: `Config/Config.sample` - document the local override workflow.
- Create: `Config/release.local.sample` - template for uncommitted SSH values.
- Create: `Release/CancelableRemoteOperation.cs` - reusable cancellation bridge for blocking remote work.
- Modify: `Release/ReleasePipeline.cs` - route SSH/SCP calls through the cancellation bridge.
- Modify: `LogExtraction/LogExtractionServices.cs` - use version-aware sort in generated shell commands.
- Create: `UI/UiOperationGate.cs` - single-operation guard for WinForms actions.
- Modify: `UI/MainForm.cs` - reject reentry, toggle busy state, and register exclusive/cancel buttons.
- Modify: `UI/MainForm.Designer.cs` - wrap operation buttons with registration helpers.
- Modify: `tests/LogExtractionTests/Program.cs` - add regressions for config overlay, remote cancellation helper, log command ordering, and UI gate behavior.

### Task 1: Secret-Safe Config Loading

**Files:**
- Modify: `tests/LogExtractionTests/Program.cs`
- Modify: `Configuration/ReleaseConfig.cs`
- Modify: `Config/release.config`
- Modify: `Config/Config.sample`
- Create: `Config/release.local.sample`

- [ ] **Step 1: Write the failing config-overlay regression**

Add this block near the existing config assertions in `tests/LogExtractionTests/Program.cs`:

```csharp
var configRoot = Path.Combine(Path.GetTempPath(), "PlantUMESReleaseConsole-config-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(configRoot);
var releaseConfigPath = Path.Combine(configRoot, "release.config");
File.WriteAllText(releaseConfigPath, """
{
  "workDir": "D:/base-work",
  "codeUpdateTool": "svn",
  "remote": {
    "updateFileName": "PlantUMesClient.ZIP",
    "servers": [
      {
        "name": "mes-1",
        "serviceName": "svc-base",
        "ssh": { "host": "base-host", "port": 22, "username": "base-user", "password": "base-pass" },
        "server": { "buildPath": "/data/base" }
      }
    ]
  }
}
""");
File.WriteAllText(Path.Combine(configRoot, "release.local.config"), """
{
  "remote": {
    "servers": [
      {
        "name": "mes-1",
        "serviceName": "svc-local",
        "ssh": { "host": "local-host", "port": 22, "username": "local-user", "password": "local-pass" },
        "server": { "buildPath": "/data/local" }
      }
    ]
  }
}
""");
var mergedConfig = ReleaseConfig.LoadOrCreate(releaseConfigPath);
AssertEqual("D:/base-work", mergedConfig.WorkDir, "base workdir preserved");
AssertEqual("svc-local", mergedConfig.Remote.EffectiveServers()[0].ServiceName, "local override service name");
AssertEqual("local-user", mergedConfig.Remote.EffectiveServers()[0].Ssh.Username, "local override username");
AssertEqual("/data/local", mergedConfig.Remote.EffectiveServers()[0].Server.BuildPath, "local override build path");
```

- [ ] **Step 2: Run the test and confirm the current loader ignores the local file**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
```

Expected: FAIL on `local override service name`, because `ReleaseConfig.LoadOrCreate(...)` only reads `release.config`.

- [ ] **Step 3: Implement baseline-plus-local loading in `ReleaseConfig`**

Replace the top of `Configuration/ReleaseConfig.cs` with this loader and helper set:

```csharp
public static ReleaseConfig LoadOrCreate(string path)
{
    if (!File.Exists(path))
    {
        var createdConfig = new ReleaseConfig();
        Save(path, createdConfig);
        return createdConfig;
    }

    var loadedConfig = LoadSingleConfig(path);
    var localOverridePath = LocalOverridePath(path);
    if (File.Exists(localOverridePath))
    {
        var localOverride = LoadSingleConfig(localOverridePath);
        MergeRemote(loadedConfig.Remote, localOverride.Remote);
    }

    loadedConfig.Database = DatabaseConfig.LoadOrCreate(DatabaseConfigPath(path));
    loadedConfig.LogExtraction ??= new LogExtractionConfig();
    loadedConfig.LogExtraction.ApplyDefaults();
    return loadedConfig;
}

private static ReleaseConfig LoadSingleConfig(string path)
{
    var json = StripHashComments(File.ReadAllText(path));
    return JsonSerializer.Deserialize<ReleaseConfig>(json, JsonOptions()) ?? new ReleaseConfig();
}

private static string LocalOverridePath(string releaseConfigPath)
{
    var configDir = Path.GetDirectoryName(Path.GetFullPath(releaseConfigPath)) ?? AppContext.BaseDirectory;
    return Path.Combine(configDir, "release.local.config");
}

private static void MergeRemote(RemoteConfig target, RemoteConfig source)
{
    if (!string.IsNullOrWhiteSpace(source.UpdateFileName)) target.UpdateFileName = source.UpdateFileName;
    if (source.StopWaitSeconds > 0) target.StopWaitSeconds = source.StopWaitSeconds;
    if (source.StartWaitSeconds > 0) target.StartWaitSeconds = source.StartWaitSeconds;
    if (!string.IsNullOrWhiteSpace(source.Ssh.Host)) target.Ssh = source.Ssh;
    if (!string.IsNullOrWhiteSpace(source.Server.BuildPath)) target.Server = source.Server;
    if (source.Servers.Count > 0) target.Servers = source.Servers;
}
```

- [ ] **Step 4: Re-run the regression**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
```

Expected: PASS through the new `svc-local` / `local-user` assertions.

- [ ] **Step 5: Sanitize the tracked config and add a local-only template**

Update `Config/release.config` so the committed file no longer contains live SSH values:

```json
"remote": {
  "updateFileName": "PlantUMesClient.ZIP",
  "stopWaitSeconds": 20,
  "servers": [
    {
      "name": "mes-1",
      "serviceName": "plantu-mes-prd",
      "ssh": {
        "host": "",
        "port": 22,
        "username": "",
        "password": ""
      },
      "server": {
        "buildPath": "/data/MesServerPRD"
      }
    }
  ]
}
```

Add this note to `Config/Config.sample` directly above the `remote` section:

```json
# 敏感 SSH 值不要写回 release.config。
# 请复制同目录下的 release.local.sample 为 release.local.config，
# 然后只在本机维护 host / username / password。
```

Create `Config/release.local.sample` with this content:

```json
{
  "remote": {
    "servers": [
      {
        "name": "mes-1",
        "serviceName": "plantu-mes-prd",
        "ssh": {
          "host": "192.168.x.x",
          "port": 22,
          "username": "root",
          "password": "replace-me"
        },
        "server": {
          "buildPath": "/data/MesServerPRD"
        }
      }
    ]
  }
}
```

- [ ] **Step 6: Build once after the config changes**

Run:

```powershell
dotnet build MesdevReleaseTool.csproj
```

Expected: `已成功生成。`

- [ ] **Step 7: Commit the config hardening slice**

```powershell
git add Configuration/ReleaseConfig.cs Config/release.config Config/Config.sample Config/release.local.sample tests/LogExtractionTests/Program.cs
git commit -m "harden release config secret handling"
```

### Task 2: Cancellable Remote Operations

**Files:**
- Modify: `tests/LogExtractionTests/Program.cs`
- Create: `Release/CancelableRemoteOperation.cs`
- Modify: `Release/ReleasePipeline.cs`

- [ ] **Step 1: Add a regression for prompt cancellation**

Append this block to `tests/LogExtractionTests/Program.cs` after the config assertions:

```csharp
var cancelHookCalled = false;
using var unblockRemote = new ManualResetEventSlim(false);
using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
await AssertThrowsAsync<OperationCanceledException>(
    () => CancelableRemoteOperation.RunAsync(
        () =>
        {
            unblockRemote.Wait(TimeSpan.FromSeconds(5));
            return new CommandResult(0, "unexpected");
        },
        () =>
        {
            cancelHookCalled = true;
            unblockRemote.Set();
        },
        cancelCts.Token),
    "cancelable remote operation");
AssertEqual(true, cancelHookCalled, "cancel hook invoked");
```

Also add this helper near the existing assertion helpers at the bottom of the same file:

```csharp
static async Task AssertThrowsAsync<TException>(Func<Task> action, string name) where TException : Exception
{
    try
    {
        await action();
        throw new InvalidOperationException($"{name}: expected {typeof(TException).Name}");
    }
    catch (TException)
    {
    }
}
```

- [ ] **Step 2: Run the test to verify the helper is still missing**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
```

Expected: compile failure because `CancelableRemoteOperation` does not exist yet.

- [ ] **Step 3: Create the reusable cancellation bridge**

Create `Release/CancelableRemoteOperation.cs`:

```csharp
namespace PlantUMESReleaseConsole;

internal static class CancelableRemoteOperation
{
    public static async Task<T> RunAsync<T>(Func<T> body, Action cancel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var workTask = Task.Run(body, CancellationToken.None);
        var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var registration = token.Register(() =>
        {
            try
            {
                cancel();
            }
            finally
            {
                cancellationObserved.TrySetResult(true);
            }
        });

        var completed = await Task.WhenAny(workTask, cancellationObserved.Task);
        if (completed == cancellationObserved.Task)
        {
            token.ThrowIfCancellationRequested();
        }

        return await workTask;
    }
}
```

- [ ] **Step 4: Route SSH and SCP through the bridge**

In `Release/ReleasePipeline.cs`, add this helper:

```csharp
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
```

Then replace the body of `SshNetCommandResultAsync(...)` with:

```csharp
private async Task<CommandResult> SshNetCommandResultAsync(RemoteServerConfig remote, string command, CancellationToken token)
{
    log($"> ssh password {remote.Ssh.Username}@{remote.Ssh.Host}:{remote.Ssh.Port} {QuoteArg(command)}");
    SshClient? client = null;
    try
    {
        return await CancelableRemoteOperation.RunAsync(() =>
        {
            client = new SshClient(PasswordConnectionInfo(remote.Ssh));
            client.Connect();
            using var result = client.RunCommand(command);
            var output = (result.Result ?? string.Empty) + (result.Error ?? string.Empty);
            LogSshNetOutput(result.Result);
            LogSshNetOutput(result.Error);
            return new CommandResult(result.ExitStatus ?? -1, output);
        },
        () => TryDispose(client),
        token);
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
```

Replace `SshNetDownloadAsync(...)` with:

```csharp
private async Task SshNetDownloadAsync(RemoteServerConfig remote, string remotePath, string localPath, CancellationToken token, string error)
{
    log($"> scp password {remote.Ssh.Username}@{remote.Ssh.Host}:{remotePath} {QuoteArg(localPath)}");
    ScpClient? client = null;
    try
    {
        await CancelableRemoteOperation.RunAsync(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
            client = new ScpClient(PasswordConnectionInfo(remote.Ssh));
            client.Connect();
            using var target = File.Create(localPath);
            client.Download(remotePath, target);
            return 0;
        },
        () => TryDispose(client),
        token);
    }
    catch (SshAuthenticationException ex)
    {
        throw new InvalidOperationException($"{error}: 认证失败，请检查用户名、密码以及服务器是否允许密码登录。{ex.Message}", ex);
    }
    catch (SshConnectionException ex)
    {
        throw new InvalidOperationException($"{error}: 连接失败，请检查主机、端口和网络。{ex.Message}", ex);
    }
}
```

Replace `SshNetUploadAsync(...)` with:

```csharp
private async Task SshNetUploadAsync(RemoteServerConfig remote, string localPath, string remotePath, CancellationToken token, string error)
{
    log($"> scp password {QuoteArg(localPath)} {remote.Ssh.Username}@{remote.Ssh.Host}:{remotePath}");
    ScpClient? client = null;
    try
    {
        await CancelableRemoteOperation.RunAsync(() =>
        {
            client = new ScpClient(PasswordConnectionInfo(remote.Ssh));
            client.Connect();
            using var source = File.OpenRead(localPath);
            client.Upload(source, remotePath);
            return 0;
        },
        () => TryDispose(client),
        token);
    }
    catch (SshAuthenticationException ex)
    {
        throw new InvalidOperationException($"{error}: 认证失败，请检查用户名、密码以及服务器是否允许密码登录。{ex.Message}", ex);
    }
    catch (SshConnectionException ex)
    {
        throw new InvalidOperationException($"{error}: 连接失败，请检查主机、端口和网络。{ex.Message}", ex);
    }
}
```

- [ ] **Step 5: Re-run the automated regression suite**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
dotnet build MesdevReleaseTool.csproj
```

Expected: the cancellation helper test passes, and the main project still builds.

- [ ] **Step 6: Manually verify stop now cuts off a long-running remote task**

Run:

```powershell
dotnet run --project MesdevReleaseTool.csproj
```

Expected:
- start a long-running log search or connection check,
- trigger `StopCurrent`,
- status returns to `已停止`,
- the UI does not wait for the full remote command duration before becoming responsive again.

- [ ] **Step 7: Commit the cancellation slice**

```powershell
git add Release/CancelableRemoteOperation.cs Release/ReleasePipeline.cs tests/LogExtractionTests/Program.cs
git commit -m "make remote operations cancellable"
```

### Task 3: Deterministic Rolled-Log Ordering

**Files:**
- Modify: `tests/LogExtractionTests/Program.cs`
- Modify: `LogExtraction/LogExtractionServices.cs`

- [ ] **Step 1: Add a regression for version-aware file ordering**

Insert these assertions next to the existing command-builder tests in `tests/LogExtractionTests/Program.cs`:

```csharp
AssertContains("| sort -zV |", command, "search command uses version sort");

var ridCommand = LogExtractionCommandBuilder.BuildRidCommand(
    commandConfig,
    new ServerConfig { BuildPath = "/PlantUMes/MesServer" },
    "202606121340597849667",
    DateTime.Parse("2026-06-12 12:59:00"),
    DateTime.Parse("2026-06-12 13:01:00"),
    100);
AssertContains("| sort -zV |", ridCommand, "rid command uses version sort");
```

- [ ] **Step 2: Run the tests and verify the current command still uses lexical sort**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
```

Expected: FAIL on `search command uses version sort`.

- [ ] **Step 3: Switch the generated shell pipeline to `sort -zV`**

In `LogExtraction/LogExtractionServices.cs`, update `BuildAwkCommand(...)`:

```csharp
return string.Format(CultureInfo.InvariantCulture,
    "cd {0} && find . -maxdepth 1 -type f \\( {1} \\) -print0 | sort -zV | xargs -0 -r awk -v from={2} -v to={3} {4} {5}",
    ShellSingleQuote(logDir),
    names,
    ShellSingleQuote(start),
    ShellSingleQuote(end),
    awkVariables,
    ShellSingleQuote(awkScript));
```

- [ ] **Step 4: Re-run the command-builder tests**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
```

Expected: PASS through the new `sort -zV` assertions.

- [ ] **Step 5: Commit the ordering fix**

```powershell
git add LogExtraction/LogExtractionServices.cs tests/LogExtractionTests/Program.cs
git commit -m "preserve rolled meslog ordering"
```

### Task 4: Serialize UI Operations and Disable Reentry

**Files:**
- Modify: `tests/LogExtractionTests/Program.cs`
- Create: `UI/UiOperationGate.cs`
- Modify: `UI/MainForm.cs`
- Modify: `UI/MainForm.Designer.cs`

- [ ] **Step 1: Add a small regression for the operation gate**

Append this block to `tests/LogExtractionTests/Program.cs`:

```csharp
var gate = new UiOperationGate();
AssertEqual(true, gate.TryEnter(), "ui gate first enter");
AssertEqual(false, gate.TryEnter(), "ui gate blocks reentry");
gate.Exit();
AssertEqual(true, gate.TryEnter(), "ui gate reopens after exit");
gate.Exit();
```

- [ ] **Step 2: Run the tests and confirm the type is still missing**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
```

Expected: compile failure because `UiOperationGate` does not exist yet.

- [ ] **Step 3: Create the single-operation guard**

Create `UI/UiOperationGate.cs`:

```csharp
using System.Threading;

namespace PlantUMESReleaseConsole;

public sealed class UiOperationGate
{
    private int _busy;

    public bool TryEnter()
    {
        return Interlocked.CompareExchange(ref _busy, 1, 0) == 0;
    }

    public void Exit()
    {
        Volatile.Write(ref _busy, 0);
    }

    public bool IsBusy => Volatile.Read(ref _busy) == 1;
}
```

- [ ] **Step 4: Integrate the gate and busy-state toggles into `MainForm`**

At the top of `UI/MainForm.cs`, add these fields:

```csharp
private readonly UiOperationGate _operationGate = new UiOperationGate();
private readonly List<Button> _exclusiveButtons = new List<Button>();
private readonly List<Button> _cancelButtons = new List<Button>();
```

Add these helper methods:

```csharp
private Button RegisterExclusiveButton(Button button)
{
    _exclusiveButtons.Add(button);
    return button;
}

private Button RegisterCancelButton(Button button)
{
    _cancelButtons.Add(button);
    return button;
}

private void SetBusyState(bool isBusy)
{
    if (InvokeRequired)
    {
        BeginInvoke(() => SetBusyState(isBusy));
        return;
    }

    foreach (var button in _exclusiveButtons) button.Enabled = !isBusy;
    foreach (var button in _cancelButtons) button.Enabled = isBusy;
}
```

Call `SetBusyState(false);` at the end of the constructor, after `InitializeComponent();`.

Then replace `RunUiTaskAsync(...)` with:

```csharp
private async Task RunUiTaskAsync(Func<CancellationToken, Task> action)
{
    if (!_operationGate.TryEnter())
    {
        SetStatus("已有操作正在运行");
        Log("已有操作正在运行，请等待当前任务完成或先停止当前任务");
        return;
    }

    _cts?.Dispose();
    _cts = new CancellationTokenSource();
    SetBusyState(true);

    try
    {
        await action(_cts.Token);
    }
    catch (OperationCanceledException)
    {
        SetStatus("已停止");
        Log("操作已停止");
    }
    catch (Exception ex)
    {
        SetStatus("失败");
        Log("失败: " + ex.Message);
        MessageBox.Show(ex.Message, "执行失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
    finally
    {
        _cts?.Dispose();
        _cts = null;
        _operationGate.Exit();
        SetBusyState(false);
    }
}
```

- [ ] **Step 5: Register the operation buttons in the designer partial**

In `UI/MainForm.Designer.cs`, wrap long-running actions with the registration helpers.

Change the log-search row to:

```csharp
keywordRow.Controls.Add(RegisterExclusiveButton(LogButton("检索", SearchLogsAsync, Color.FromArgb(14, 116, 144))), 2, 0);
keywordRow.Controls.Add(RegisterCancelButton(LogButton("取消", StopCurrent, Color.FromArgb(127, 29, 29))), 3, 0);
```

Change the RID extraction row to:

```csharp
buttons.Controls.Add(RegisterExclusiveButton(LogButton("按 RID 抽取完整日志", ExtractSelectedRidLogsAsync, Color.FromArgb(14, 116, 144))), 0, 0);
```

Change the top action rows to:

```csharp
firstRow.Controls.Add(RegisterExclusiveButton(Button("环境检查", CheckEnvironmentAsync, Palette.Slate)), 0, 0);
firstRow.Controls.Add(RegisterExclusiveButton(Button("测试连接", TestConnectionsAsync, Palette.Slate)), 1, 0);
secondRow.Controls.Add(RegisterExclusiveButton(Button("1 编译打包", BuildAsync, Palette.Green)), 0, 0);
secondRow.Controls.Add(RegisterExclusiveButton(Button("2 替换生成", GenerateAsync, Palette.Blue)), 1, 0);
secondRow.Controls.Add(RegisterExclusiveButton(Button("3 执行发版", DeployAsync, Palette.Orange)), 2, 0);
secondRow.Controls.Add(RegisterExclusiveButton(Button("状态检查", CheckServiceStatusAsync, Palette.Red)), 3, 0);
```

Leave navigation-only actions such as `OpenLogFolder`, `OpenConfigFile`, and `OpenArtifacts` unregistered so they remain available while work is running.

- [ ] **Step 6: Run the regression suite and manually verify the button state**

Run:

```powershell
dotnet run --project tests/LogExtractionTests/LogExtractionTests.csproj
dotnet run --project MesdevReleaseTool.csproj
```

Expected:
- automated tests pass,
- while a long-running action is active, `1 编译打包` / `2 替换生成` / `3 执行发版` / `检索` / `按 RID 抽取完整日志` are disabled,
- clicking the same action twice no longer starts two concurrent operations,
- after completion or cancellation, the buttons are enabled again.

- [ ] **Step 7: Commit the UI serialization slice**

```powershell
git add UI/UiOperationGate.cs UI/MainForm.cs UI/MainForm.Designer.cs tests/LogExtractionTests/Program.cs
git commit -m "serialize release console operations"
```

## Self-Review

- Spec coverage for the four review findings:
  - committed SSH secrets -> Task 1
  - ineffective cancellation -> Task 2
  - rolled-log ordering bug -> Task 3
  - concurrent UI actions / unclear operation sequencing -> Task 4
- Placeholder scan: no `TODO`, `TBD`, or "write tests later" gaps remain.
- Type consistency:
  - `CancelableRemoteOperation.RunAsync(...)` is defined in Task 2 before later tasks rely on it.
  - `UiOperationGate` and `RegisterExclusiveButton(...)` / `RegisterCancelButton(...)` are defined in Task 4 before the designer changes use them.

Plan complete and saved to `docs/superpowers/plans/2026-06-15-release-console-hardening.md`. Two execution options:

**1. Subagent-Driven (recommended)** - I dispatch a fresh subagent per task, review between tasks, fast iteration

**2. Inline Execution** - Execute tasks in this session using executing-plans, batch execution with checkpoints

**Which approach?**
