# log-extraction Specification

## Purpose
TBD - captures the log extraction capability added by the add-log-extraction-tab change.

## Requirements
### Requirement: 日志提取 Tab 位置
系统 MUST 在主窗口新增标题为 `日志提取` 的一级 Tab，并将其放在第二个位置。

#### Scenario: Tab 显示在第二位
- **WHEN** 应用主窗口显示
- **THEN** 一级 Tab 顺序必须包含 `发布控制台`、`日志提取`、`配置中心`，且 `日志提取` 位于第二个位置

### Requirement: 复用服务器来源
系统 MUST 使用当前 MES 发版服务器配置作为日志提取的唯一服务器来源。

#### Scenario: 从发版配置加载服务器
- **WHEN** 用户打开日志提取 Tab
- **THEN** 服务器选择器必须列出 `Remote.EffectiveServers()` 返回的服务器

#### Scenario: 不需要独立服务器配置
- **WHEN** 发版服务器已经完成配置
- **THEN** 日志提取必须能够运行，且不要求用户维护第二套服务器列表

### Requirement: 统一日志检索入口
系统 MUST 在第一版提供统一日志检索入口，不区分 MES 客户端报错和 EIS 报错。

#### Scenario: 不展示日志类型选择
- **WHEN** 用户打开日志提取 Tab
- **THEN** 界面不应要求用户选择 MES 或 EIS 类型

#### Scenario: 默认检索所有服务器
- **WHEN** 用户未手动缩小服务器范围
- **THEN** 系统必须默认检索 `Remote.EffectiveServers()` 返回的所有服务器

### Requirement: 默认日志目录和文件范围
系统 MUST 在配置缺失时默认从每台服务器的 `server.BuildPath/log` 目录检索 MES 日志文件。

#### Scenario: 默认日志目录来自发版服务器 buildPath
- **WHEN** 日志类型未显式配置远程目录
- **THEN** 系统必须使用对应服务器的 `server.BuildPath/log` 作为远程日志目录

#### Scenario: 检索当前和滚动日志文件
- **WHEN** 用户执行日志检索
- **THEN** 系统必须覆盖当前日志文件 `meslog.log` 和滚动日志文件 `meslog-yyyy-MM-dd.seq.log`

#### Scenario: 按日期范围限制滚动日志文件
- **WHEN** 用户提供时间范围
- **THEN** 系统必须优先按日期匹配对应的 `meslog-yyyy-MM-dd.*.log` 文件，并且仍可包含当前写入的 `meslog.log`

### Requirement: 远程关键字检索
系统 MUST 基于关键字，在选定服务器和默认日志文件范围内检索远程日志。

#### Scenario: 关键字检索返回结构化命中
- **WHEN** 用户输入关键字并开始检索
- **THEN** 系统必须返回包含服务器、文件、行号、时间、RID、SVC 和命中内容的命中结果

#### Scenario: 结果表只展示必要列
- **WHEN** 检索结果显示在表格中
- **THEN** 表格必须只展示服务器、文件、行号、时间、RID、SVC、命中内容这些主要列

#### Scenario: 默认限制每台服务器返回 100 条
- **WHEN** 用户未显式修改最大结果数
- **THEN** 系统必须将每台服务器最大命中数限制为 100 条

#### Scenario: 检索受时间范围限制
- **WHEN** 用户提供时间范围
- **THEN** 系统必须在配置 pattern 支持的情况下，将被检索的日志文件或命令过滤条件限制在该时间范围内

#### Scenario: 检索可以取消
- **WHEN** 用户取消正在运行的检索
- **THEN** 系统必须停止尚未完成的远程任务，并保留已经返回的结果

### Requirement: 按 rid 提取上下文
系统 MUST 从命中记录或附近上下文提取 RID，并允许用户基于 RID 抽取完整服务调用日志。

#### Scenario: 从 MES 日志头部提取 rid
- **WHEN** 命中行或上下文包含 `RID=[202606121340597849667]` 这类字段
- **THEN** 系统必须按默认规则 `RID=\[([^\]]+)\]` 提取 rid 值

#### Scenario: 从错误命中中提取 rid
- **WHEN** 检索结果包含符合配置规则的 rid
- **THEN** 结果行必须将提取出的 rid 显示为独立字段

#### Scenario: 按 RID 抽取完整服务调用
- **WHEN** 用户选择包含 RID 的结果并请求抽取完整日志
- **THEN** 系统必须抽取从同 RID 的 `[SERVICE]` 且 `BEGIN_END=[BEGIN]` 记录开始，到同 RID 的 `[SERVICE]` 且 `BEGIN_END=[END]` 记录结束之间的日志

#### Scenario: RID 边界不完整时保留可见记录
- **WHEN** 系统找不到同 RID 的 BEGIN 或 END 记录
- **THEN** 系统必须返回同文件、同 RID 的所有可见记录，并标记边界不完整

### Requirement: MES 日志格式解析
系统 MUST 按 MES 日志头部和多行详情格式解析命中记录和 RID 抽取结果。

#### Scenario: 解析日志头部字段
- **WHEN** 命中片段包含以 `[SERVICE]`、`[SQL]` 或 `[SYSTEM]` 开头的日志头部
- **THEN** 系统必须尽量解析 `HOST`、`RID`、`TID`、`TIME`、`SVC`、`BEGIN_END` 等 `KEY=[value]` 字段

#### Scenario: 按头部行识别单条日志记录
- **WHEN** 日志中出现匹配 `^\[(SERVICE|SQL|SYSTEM|[A-Z_]+)\]` 的头部行
- **THEN** 系统必须将该行视为一条新日志记录的开始，并将直到下一条头部行之前的续行归属到该记录

#### Scenario: 保留多行参数和结果
- **WHEN** 命中片段包含跟在头部之后的 `PARAMETER`、SQL 文本、`RESULT` 或查询参数多行内容
- **THEN** 系统必须在详情面板和保存片段中保留这些多行内容

#### Scenario: 关键字命中续行时归属头部记录
- **WHEN** 关键字命中 `PARAMETER`、SQL、`RESULT` 或查询参数续行
- **THEN** 系统必须把该命中归属到前一个头部记录，并使用该头部记录的时间、RID 和 SVC 展示结果

### Requirement: 日志片段保存
系统 MUST 将选中的检索结果或 RID 完整服务调用日志保存为本地日志片段文件，并且默认不下载完整远程日志。

#### Scenario: 用户保存选中命中
- **WHEN** 用户选择一个或多个检索命中并执行保存
- **THEN** 系统必须写入包含命中元数据和周边上下文的本地片段文件

#### Scenario: 默认不下载完整日志
- **WHEN** 用户执行关键字检索或 RID 完整服务调用抽取
- **THEN** 系统必须只下载生成的片段或命令输出，除非用户明确进入完整文件下载流程

### Requirement: 局部失败处理
系统 MUST 在日志提取过程中按服务器独立处理失败。

#### Scenario: 单台服务器检索失败
- **WHEN** 一个选中服务器发生 SSH 连接失败或命令执行失败
- **THEN** 系统必须记录该服务器失败，并继续返回其他选中服务器的结果

#### Scenario: 失败详情可见
- **WHEN** 远程检索或片段保存操作失败
- **THEN** 系统必须在日志提取操作日志中展示受影响服务器、操作和错误信息

### Requirement: 安全构造远程命令
系统 MUST 对用户输入进行安全参数转义后再构造远程检索命令。

#### Scenario: 关键字包含 shell 敏感字符
- **WHEN** 用户搜索的关键字包含引号、空格、管道符、分号或美元符号
- **THEN** 远程命令必须将该关键字视为搜索文本，而不是可执行 shell 语法
