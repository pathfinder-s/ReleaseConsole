## Why

日志提取操作现在会把检索进度、远程命令输出或失败信息写入发版控制台的总览日志，导致发版日志被非发版操作污染。用户已经明确不需要日志提取的“操作日志”区域，因此日志提取不应继续复用发版日志通道。

## What Changes

- 隔离日志提取和发版控制台的日志通道。
- 日志提取的检索、RID 抽取、保存片段等操作不再向发版控制台总览日志追加内容。
- 日志提取远程命令执行不再使用 `ReleasePipeline` 的发版 `log` 回调作为输出通道。
- 保留必要的用户反馈：状态栏、结果表、预览区域、失败提示仍应可用。
- 不恢复底部“操作日志”框，不新增用户需要配置的日志相关配置项。

## Capabilities

### New Capabilities

None.

### Modified Capabilities
- `log-extraction`: 增加日志通道隔离要求，防止日志提取操作污染发版控制台日志。

## Impact

- Affected code: `UI/MainForm.cs`、`Release/ReleasePipeline.cs`、`LogExtraction/LogExtractionServices.cs`。
- Affected behavior: 日志提取操作不再出现在发版控制台总览日志中。
- Existing log extraction parsing、RID 抽取、保存格式、远程命令构造不应改变。
- No new configuration key, dependency, or UI panel is intended.
