## Context

当前项目是一个 WinForms 发版工具，代码已经从单一发布控制台扩展到配置中心和日志提取能力。主要压力点集中在三个文件：

- `MainForm.cs` 同时包含发版按钮行为、日志提取行为、配置加载、UI 日志刷新、本地文件打开等逻辑。
- `MainForm.Designer.cs` 不只是 Designer 生成代码，还包含大量手写布局构建逻辑。
- `ReleaseServices.cs` 同时包含命令执行、版本更新、编译打包、替换生成、部署、SSH/SCP、构建环境解析、solution 过滤等逻辑。

本次重构目标是让项目目录表达主要业务能力，降低定位成本，但不追求把每个 helper 都拆成独立文件。尤其日志提取能力目前比较集中，相关 DTO、parser、formatter、command builder 和 service 可以继续保留在一个文件里，避免过度拆分。

## Goals / Non-Goals

**Goals:**

- 将源代码整理到少量、稳定的功能目录中：`UI/`、`Release/`、`LogExtraction/`、`Configuration/`。
- 保留现有 `Config/` 目录作为运行配置文件目录，不放 C# 源码，避免和配置源码混淆。
- 保持现有 namespace、业务行为、UI 行为、配置格式、发布输出和测试行为不变。
- 让发版相关代码从根目录大文件中移出，形成更清楚的发版模块。
- 让日志提取保持单文件模块，不拆出只被调用一次的小文件。

**Non-Goals:**

- 不重写 WinForms UI 布局。
- 不引入 MVVM、依赖注入容器或新框架。
- 不改变 `Release.config`、`database.config` 或 sample 文件语义。
- 不改变日志提取规则、RID 抽取规则、远程命令逻辑或保存格式。
- 不在本次重构中拆分 `MainForm` 到每个 Tab 一个文件，除非构建或资源依赖要求。

## Decisions

### Decision 1: 使用少量功能目录，而不是细粒度技术目录

最终目录目标：

```text
UI/
Configuration/
Release/
LogExtraction/
Config/
tests/
openspec/
```

理由：当前项目规模还不需要 `Services/Models/Helpers/Parsers` 这类横向技术目录。按功能目录组织可以让维护者先找到“发版”“日志提取”“配置”“界面”，再看文件内容。

备选方案：把所有 DTO、parser、formatter、helper 都拆成独立目录。这个方案会制造太多只服务单一功能的小文件，跳转成本高，不适合当前阶段。

### Decision 2: `LogExtractionServices.cs` 保持单文件

日志提取相关类型集中服务同一个能力，且已有测试覆盖主要解析和命令构造行为。保持单文件可以保留 locality：修改日志格式、命令构造、预览格式时不需要跨多个文件来回跳转。

备选方案：拆成 `LogExtractionModels.cs`、`MesLogParser.cs`、`LogExtractionFormatter.cs`、`LogExtractionCommandBuilder.cs`、`LogExtractionService.cs`。该方案结构更“标准”，但对当前功能偏过度。

### Decision 3: `ReleaseServices.cs` 拆到 `Release/`，但只做必要文件拆分

发版模块复杂度明显高于日志提取，至少应拆出：

- `ReleasePipeline.cs`
- `ReleaseModels.cs`
- `VersionUpdateService.cs`
- `CommandRunner.cs`

理由：发版流程包含多个不同心智模型，且后续最可能继续扩展。把模型、命令执行、版本更新、主流程分开，可以减少单文件滚动成本。

备选方案：一次性拆出构建环境解析、solution 过滤、SSH/SCP、部署 workflow 等更多文件。这个方向长期可能有价值，但第一版重构不做，避免同时移动太多代码。

### Decision 4: `Configuration/ReleaseConfig.cs` 暂时保持单文件

配置文件中包含模型、加载保存、默认值和校验。虽然可以进一步拆分，但当前它们都围绕同一个配置语境，先移动到 `Configuration/` 即可。

备选方案：拆成 `ReleaseConfigModels.cs`、`ReleaseConfigStore.cs`、`ReleaseConfigValidator.cs`。这会让目录更细，但当前收益不如先拆发版模块。

### Decision 5: `UI/` 保留 WinForms 相关文件

`MainForm.cs`、`MainForm.Designer.cs`、`MainForm.resx`、`ReplaceFileSelectionForm.cs` 放入 `UI/`。这能让根目录更干净，同时保留 WinForms partial/resource 的直观关系。

备选方案：把 `MainForm` 拆成 `MainForm.Release.cs`、`MainForm.LogExtraction.cs`、`MainForm.Config.cs`。这可以作为后续重构，但本次用户明确希望不要过细。

## Risks / Trade-offs

- 文件移动可能影响 WinForms resource 关联 → 保留 `MainForm.Designer.cs`、`MainForm.resx` 的 `DependentUpon` 设置，并通过构建验证。
- `.csproj` 中已有显式 `Compile Update` 和资源配置 → 移动后需要同步路径，避免 Designer/resource 丢失。
- 只移动 `LogExtractionServices.cs` 不拆内部类型 → 单文件仍偏长，但符合当前“简单功能不过度拆”的目标。
- 发版模块只做有限拆分 → `ReleasePipeline.cs` 可能仍然较大，但这比一次性大拆更可控。
- 无 `git` 可用时难以查看移动历史 → 实施时应保持一次性清晰移动，并用构建和测试验证行为不变。
