## ADDED Requirements

### Requirement: 日志提取日志通道隔离
系统 MUST 将日志提取操作的进度、远程命令输出和失败反馈与发版控制台总览日志隔离，避免非发版操作污染发版日志。

#### Scenario: 检索不写入发版总览日志
- **WHEN** 用户在日志提取 Tab 执行关键字检索
- **THEN** 系统 MUST NOT 向发版控制台总览日志追加日志提取进度、远程 grep/awk 命令输出或检索完成摘要

#### Scenario: RID 抽取不写入发版总览日志
- **WHEN** 用户在日志提取 Tab 执行按 RID 抽取完整日志
- **THEN** 系统 MUST NOT 向发版控制台总览日志追加 RID 抽取进度、远程命令输出或抽取完成摘要

#### Scenario: 保存片段不写入发版总览日志
- **WHEN** 用户在日志提取 Tab 保存命中片段或 RID 完整日志
- **THEN** 系统 MUST NOT 向发版控制台总览日志追加保存成功或保存失败消息

#### Scenario: 日志提取失败反馈仍可见
- **WHEN** 日志提取检索、RID 抽取或保存片段失败
- **THEN** 系统 MUST 通过状态栏、结果失败信息或 MessageBox 向用户反馈错误
- **AND** 系统 MUST NOT 依赖发版控制台总览日志作为唯一错误反馈

#### Scenario: 不恢复操作日志面板
- **WHEN** 用户打开日志提取 Tab
- **THEN** 系统 MUST NOT 显示底部或额外的日志提取操作日志面板
