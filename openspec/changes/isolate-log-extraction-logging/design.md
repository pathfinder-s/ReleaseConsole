## Context

当前日志提取操作会进入发版控制台日志，主要来自三处实现耦合：

- `UI/MainForm.cs` 的 `AppendLogExtractionLog()` 会调用 `WriteLogFile(LogChannel.Summary, ...)`，因此日志提取进度会写入总览日志文件。
- `UI/MainForm.cs` 的日志提取操作复用 `RunUiTaskAsync()`，该方法在取消或异常时调用 `Log()`，因此日志提取失败也会写入发版控制台总览。
- `Release/ReleasePipeline.cs` 的 `SearchLogsAsync()` 和 `ExtractRidLogsAsync()` 使用 `new LogExtractionService(config, SshCommandResultAsync, log)`，远程命令执行过程会复用发版 `log` 回调。

用户已经要求删除底部日志提取操作日志框，因此本次不应通过恢复 UI 操作日志来解决，而是让日志提取不再写入发版总览日志。

## Goals / Non-Goals

**Goals:**

- 日志提取的检索、RID 抽取、保存片段、失败处理不再写入发版控制台总览日志。
- 日志提取远程命令执行不再把命令输出写入发版控制台总览。
- 保留状态栏、结果表、预览框、MessageBox 等必要反馈。
- 保持日志提取结果格式、RID 抽取完整性、保存文件格式不变。

**Non-Goals:**

- 不恢复或新增底部“操作日志”框。
- 不新增 `Release.config` 中的日志提取配置项。
- 不改变发版操作本身的日志行为。
- 不改变前端编译、后端编译或发布流程日志文件。

## Decisions

### Decision 1: 为日志提取使用独立的 UI task 包装

新增或改造日志提取调用路径，使日志提取不再使用会调用 `Log()` 的通用 `RunUiTaskAsync()` 错误处理。日志提取异常应通过状态栏和 MessageBox 反馈，必要时可写入预览区或直接显示错误，但不写入发版总览日志。

备选方案：继续使用 `RunUiTaskAsync()`，加参数控制是否写总览日志。这个方案可行，但容易让发版和日志提取继续共享同一个日志语义，后续再次误用。

### Decision 2: `LogExtractionService` 的 log 回调默认静默

日志提取服务仍可保留内部 `Action<string>` 参数以降低改动范围，但从 UI 发起日志提取时传入静默回调，避免远程命令输出进入发版日志。服务返回的结构化结果和 failures 仍由调用方展示。

备选方案：移除 `LogExtractionService` 的 log 参数。这个方案更彻底，但会扩大接口改动；本次只需要隔离发版日志污染。

### Decision 3: `AppendLogExtractionLog()` 不再写 `LogChannel.Summary`

如果保留该方法，它只能用于日志提取局部反馈，不应再调用 `WriteLogFile(LogChannel.Summary, ...)`。由于当前操作日志 UI 已不需要，实施时可以进一步删除 `_txtLogOperationLog` 相关字段和调用，或让方法变为局部状态反馈。

备选方案：把日志提取进度写入单独文件。用户当前不需要操作日志，本次不新增该行为。

## Risks / Trade-offs

- 日志提取失败不再出现在总览日志中，事后追踪信息减少 → 通过 MessageBox、状态栏、结果 failures 保留即时反馈。
- 静默远程命令输出可能隐藏 SSH 命令细节 → 结构化失败结果仍应展示服务器、操作和错误信息。
- 删除 `_txtLogOperationLog` 相关代码可能影响未显示控件引用 → 通过构建和日志提取测试验证。
- 保留 `RunUiTaskAsync()` 给发版使用，新增日志提取专用 wrapper 会带来少量重复 → 换取日志语义清晰，避免继续污染发版日志。
