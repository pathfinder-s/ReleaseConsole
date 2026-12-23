## Context

日志提取功能目前由 `MainForm` 收集关键字、服务器、时间范围和最大命中数，经 `ReleasePipeline.SearchLogsAsync` / `ExtractRidLogsAsync` 进入 `LogExtractionService`。真正耗时集中在远端 SSH 命令：`LogExtractionService.SearchAsync` 对选中服务器逐台 `await`，`ExtractRidAsync` 又按 `服务器 + RID` 分组逐个执行命令。

现有命令已经做过几类有效收敛：默认时间范围为 3 小时，最大查询范围 24 小时；默认日志模式会根据日期生成具体 `meslog-yyyy-MM-dd*.log`；关键字检索使用 `find -newermt <start>` 按文件修改时间过滤；命中后再用 `awk` 输出结构化标记记录。因此本次优化不应先推翻远端过滤策略，而应优先消除多服务器串行等待和 RID 重复扫描。

## Goals / Non-Goals

**Goals:**

- 将多服务器关键字检索从串行等待改为受控并发，使六台服务器的总耗时接近最慢单台耗时加少量本地解析开销。
- 将 RID 抽取从每个 `服务器 + RID` 单独扫描改为按服务器批量扫描，减少同一台服务器的重复 `find + awk`。
- 控制远端 CPU 和 IO 压力，不能通过无限并发、扩大扫描范围或重复读取日志来换取客户端更快返回。
- 保留现有局部失败模型：某台服务器失败只进入 `Failures`，不影响其他服务器结果。
- 增加足够的耗时日志，能判断瓶颈在远端命令、输出解析还是整体编排。
- 保持 UI 操作入口、保存格式、时间范围限制、文件模式过滤和 shell 转义策略不变。

**Non-Goals:**

- 不改造为后台索引、集中式日志平台或数据库查询。
- 不下载完整远端日志到本地后再搜索。
- 不增加第三方依赖。
- 不改变发版、部署、配置文件结构。
- 不以牺牲 RID 完整调用边界为代价只返回单条命中上下文。

## Decisions

### 1. 日志检索按服务器受控并发

在 `LogExtractionService.SearchAsync` 中为每台服务器创建独立任务，每个任务内部构造命令、执行 SSH、解析输出，并返回该服务器自己的命中和失败。外层用 `Task.WhenAll` 汇总结果，避免多个任务直接写共享 `List<T>`。

并发上限使用内部常量控制，例如 `MaxConcurrentServers = 6`，实际并发数取 `Min(选中服务器数, MaxConcurrentServers)`。当前场景正好是六台服务器，能直接覆盖用户痛点；未来服务器更多时也避免瞬间打开过多 SSH 连接。

替代方案是无上限 `Task.WhenAll`。实现最简单，但当配置扩展到更多服务器时会给本机、堡垒机或目标机带来突发连接压力，因此不采用。

### 2. 优化不得扩大远端扫描成本

关键字检索继续使用 `BuildFilePatterns` 的日期文件名收敛、`find -maxdepth 1`、`-newermt <start>`、`grep -F -i -l` 和后续 `awk` 解析。RID 抽取批处理必须减少同一服务器的重复扫描次数，不能为了批量化而扫描比当前时间范围和文件模式更多的日志文件。

远端命令应遵守这些约束：

- 每台服务器同一轮关键字检索最多一个远端搜索命令。
- 每台服务器同一轮 RID 抽取最多一个批量 RID 命令。
- 不使用递归全目录扫描，不读取 `server.BuildPath/log` 之外的文件。
- 不取消 `maxResultsPerServer`、24 小时时间范围、日期文件模式和 `-newermt` 过滤。
- 不把完整远端日志下载到本地。

实现验证时在 UAT 177.13 上记录命令耗时，并尽量观察命令执行期间 CPU/IO 是否有明显异常；如果实际压力不可接受，应优先降低并发上限或回退到更保守的执行策略。

### 3. RID 抽取按服务器批量执行

`ExtractRidAsync` 先按服务器聚合选中命中的 RID 列表，每台服务器只执行一次远端 RID 抽取命令。远端 `awk` 在同一个文件扫描过程中识别记录里的 RID，只输出属于目标 RID 集合的记录；本地继续使用 `MesLogParser.ParseMarkedRecords` 解析，再对每个 RID 调用 `ExtractRidFromRecords` 形成结果。

命令构造器新增批量入口，例如 `BuildRidCommand(config, server, IReadOnlyCollection<string> rids, startTime, endTime, maxLinesPerRid)`，保留单 RID 重载作为兼容包装。RID 列表必须通过现有 `ShellSingleQuote` 转义后传给 awk 变量，不拼接未转义 shell 片段。

替代方案是只并发现有单 RID 命令。它能减少等待，但用户选中同一台服务器多个 RID 时仍会重复扫描同一批日志文件，远端 CPU 和 IO 浪费明显，因此只作为最小回退方案。

### 4. 保留现有关键字命令的文件范围策略

关键字检索继续使用 `BuildFilePatterns` 的日期文件名收敛、`find -maxdepth 1`、`-newermt <start>`、`grep -F -i -l` 和后续 `awk` 解析。当前症状已经在这些过滤存在后仍然发生，继续微调单台命令前应先用并发和批处理消除确定性瓶颈。

实现后通过日志比较每台服务器 `remote search command elapsed` 和整体 `log search total elapsed`。如果单台仍稳定 10 到 20 秒，后续再针对远端 awk/grep 做二阶段优化。

### 5. 耗时日志写入主日志通道

`ReleasePipeline` 创建 `LogExtractionService` 时应传入主 `log` 委托，而不是空委托。日志提取服务记录：

- 本次选中服务器数、并发上限、时间范围。
- 每台服务器远端命令耗时、解析后命中数或失败原因。
- 整体检索/抽取耗时、总命中数、失败数。

远端命令输出仍使用 quiet 模式，避免把大段日志内容写入发布控制台日志。

## Risks / Trade-offs

- 并发 SSH 连接可能增加目标机瞬时负载 -> 使用内部并发上限，并保持最大结果数和时间范围限制。
- 客户端总耗时下降可能掩盖服务器 CPU/IO 压力上升 -> UAT 验证必须观察远端命令耗时和服务器负载；如果压力明显，先降低并发上限或调整命令策略。
- 多任务日志顺序不再严格按服务器配置顺序 -> 结果汇总时按原服务器顺序拼接，日志允许按完成顺序记录耗时。
- 批量 RID 命令的 awk 逻辑更复杂，且目标服务器 awk 版本暂不确定 -> 增加命令字符串测试、批量解析测试和单 RID 兼容测试；实现过程中允许连接当前 UAT 环境的 177.13 服务器做兼容性验证。
- 批量 RID 输出可能包含更多记录 -> 继续按时间范围、文件模式和每 RID 最大记录数限制输出规模。
- 某台服务器失败时 `Task.WhenAll` 不能让异常提前终止整体 -> 每个服务器任务内部捕获非取消异常并返回 failure，取消异常继续向外抛出。

## Migration Plan

1. 修改服务层编排和命令构造器，不改变 UI 和配置。
2. 扩展现有 `LogExtractionTests`，先证明并发总耗时、局部失败、批量 RID 输出和取消行为。
3. 运行日志提取测试和项目构建。
4. 在当前 UAT 环境 177.13 服务器上执行一次小范围日志检索和批量 RID 抽取验证，确认远端 awk、find、grep 组合可用。
5. 如发现目标环境不接受批量 awk 变量，保留单 RID 重载并可在实现中回退到现有命令路径。

## Open Questions

- 目标服务器的 awk 版本是否全部支持当前计划使用的数组、`split`、`nextfile` 语法暂不确定；实现阶段以 UAT 177.13 服务器实测结果为准。
