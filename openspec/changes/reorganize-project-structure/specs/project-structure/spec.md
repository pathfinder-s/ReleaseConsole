## ADDED Requirements

### Requirement: 源码目录按主要能力组织
系统 MUST 将 C# 源码组织到少量功能目录中，使根目录不再堆放主要业务源码文件。

#### Scenario: 源码目录清单
- **WHEN** 重构完成后查看项目根目录
- **THEN** 主要 C# 源码 MUST 位于 `UI/`、`Configuration/`、`Release/`、`LogExtraction/` 这些目录中

#### Scenario: 运行配置目录不混放源码
- **WHEN** 查看 `Config/` 目录
- **THEN** `Config/` MUST 继续作为运行配置文件目录使用，且不应放置 C# 源码文件

### Requirement: UI 文件保持 WinForms 关联
系统 MUST 将 WinForms 窗口相关文件集中在 `UI/` 目录，并保持 Designer 和 resource 关联有效。

#### Scenario: MainForm 文件归属
- **WHEN** 查看 `UI/` 目录
- **THEN** `MainForm.cs`、`MainForm.Designer.cs`、`MainForm.resx` 和 `ReplaceFileSelectionForm.cs` MUST 位于该目录中

#### Scenario: MainForm 仍可构建
- **WHEN** 执行项目构建
- **THEN** WinForms Designer partial class 和 `MainForm.resx` resource MUST 正确参与构建

### Requirement: 发版模块集中到 Release 目录
系统 MUST 将发版流程相关源码集中到 `Release/` 目录，提升发版代码的可导航性。

#### Scenario: 发版源码文件归属
- **WHEN** 查看 `Release/` 目录
- **THEN** 该目录 MUST 包含 `ReleasePipeline.cs`、`ReleaseModels.cs`、`VersionUpdateService.cs` 和 `CommandRunner.cs`

#### Scenario: 发版行为保持不变
- **WHEN** 用户执行环境检查、编译打包、替换生成、执行发版或状态检查
- **THEN** 对外行为、日志语义、配置读取和错误提示 MUST 与重构前保持一致

### Requirement: 日志提取保持单文件模块
系统 MUST 将日志提取能力移动到 `LogExtraction/`，但不应把只服务日志提取的一次性 helper 过度拆分成多个文件。

#### Scenario: 日志提取文件归属
- **WHEN** 查看 `LogExtraction/` 目录
- **THEN** 日志提取源码 MUST 保持在 `LogExtractionServices.cs` 一个主要文件中

#### Scenario: 日志提取行为保持不变
- **WHEN** 用户执行关键字检索、点击命中预览、按 RID 抽取完整日志或保存片段
- **THEN** 返回结果、预览格式、保存格式、RID 抽取边界和远程命令语义 MUST 与重构前保持一致

### Requirement: 配置源码集中到 Configuration 目录
系统 MUST 将配置模型、加载保存和校验源码移动到 `Configuration/`，同时保持配置文件格式不变。

#### Scenario: 配置源码文件归属
- **WHEN** 查看 `Configuration/` 目录
- **THEN** `ReleaseConfig.cs` MUST 位于该目录中

#### Scenario: 配置行为保持不变
- **WHEN** 应用加载、创建、保存或校验配置
- **THEN** `release.config`、`database.config` 和 sample 文件的格式、默认值和兼容行为 MUST 与重构前保持一致

### Requirement: 重构不改变发布产物和验证命令
系统 MUST 在目录重构后继续支持现有构建、测试和发布命令。

#### Scenario: 构建通过
- **WHEN** 执行 `dotnet build MesdevReleaseTool.csproj --no-restore`
- **THEN** 构建 MUST 成功，且不应出现由目录移动引入的新错误

#### Scenario: 日志提取测试通过
- **WHEN** 执行 `dotnet run --project tests\LogExtractionTests\LogExtractionTests.csproj --no-restore`
- **THEN** 日志提取测试 MUST 成功

#### Scenario: 发布输出仍可生成
- **WHEN** 执行 `dotnet publish MesdevReleaseTool.csproj -c Release -r win-x64 --self-contained false -o publish-native-ssh`
- **THEN** 发布输出 MUST 成功生成到 `publish-native-ssh`
