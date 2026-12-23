## 1. 准备目录和低风险移动

- [x] 1.1 创建 `UI/`、`Configuration/`、`Release/`、`LogExtraction/` 源码目录
- [x] 1.2 将 `MainForm.cs`、`MainForm.Designer.cs`、`MainForm.resx`、`ReplaceFileSelectionForm.cs` 移动到 `UI/`
- [x] 1.3 将 `ReleaseConfig.cs` 移动到 `Configuration/`
- [x] 1.4 将 `LogExtractionServices.cs` 移动到 `LogExtraction/`

## 2. 发版模块有限拆分

- [x] 2.1 从 `ReleaseServices.cs` 中拆出 `CommandRunner.cs`
- [x] 2.2 从 `ReleaseServices.cs` 中拆出 `VersionUpdateService.cs`
- [x] 2.3 从 `ReleaseServices.cs` 中拆出发版 DTO 和候选文件模型到 `ReleaseModels.cs`
- [x] 2.4 将剩余发版主流程保留为 `ReleasePipeline.cs`

## 3. 项目文件和资源关联

- [x] 3.1 更新 `MesdevReleaseTool.csproj` 中 `MainForm.cs`、`MainForm.Designer.cs`、`MainForm.resx` 的路径配置
- [x] 3.2 确认 `Config/` 目录仍只承载运行配置文件和 sample 文件
- [x] 3.3 确认所有移动后的源码仍使用 `PlantUMESReleaseConsole` namespace，不引入业务命名变更

## 4. 行为验证

- [x] 4.1 运行 `dotnet build MesdevReleaseTool.csproj --no-restore`
- [x] 4.2 运行 `dotnet run --project tests\LogExtractionTests\LogExtractionTests.csproj --no-restore`
- [x] 4.3 运行 `dotnet publish MesdevReleaseTool.csproj -c Release -r win-x64 --self-contained false -o publish-native-ssh`
- [x] 4.4 检查发布输出仍生成到 `publish-native-ssh`，且没有新增配置文件语义变化
