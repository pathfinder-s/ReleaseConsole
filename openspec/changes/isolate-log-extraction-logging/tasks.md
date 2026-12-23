## 1. 定位并隔离日志通道

- [ ] 1.1 确认日志提取写入发版总览日志的路径：`AppendLogExtractionLog()`、`RunUiTaskAsync()`、`ReleasePipeline` 传入 `LogExtractionService` 的 `log` 回调
- [ ] 1.2 移除或改造 `AppendLogExtractionLog()` 对 `LogChannel.Summary` 的写入，确保日志提取进度不再进入发版总览日志
- [ ] 1.3 为日志提取操作使用独立的异步任务包装，失败和取消不再调用发版 `Log()`
- [ ] 1.4 调整日志提取服务创建方式，使远程命令输出不再通过发版 `log` 回调进入总览日志

## 2. 清理不需要的操作日志 UI 依赖

- [ ] 2.1 删除或停止使用 `_txtLogOperationLog` 相关字段和初始化代码
- [ ] 2.2 确认日志提取 Tab 不恢复底部或额外的操作日志面板
- [ ] 2.3 保留必要用户反馈：状态栏、结果表、预览框、MessageBox 或失败结果

## 3. 行为验证

- [ ] 3.1 运行 `dotnet build MesdevReleaseTool.csproj --no-restore`
- [ ] 3.2 运行 `dotnet run --project tests\LogExtractionTests\LogExtractionTests.csproj --no-restore`
- [ ] 3.3 通过代码检查确认日志提取路径不再调用发版 `Log()` 或 `WriteLogFile(LogChannel.Summary, ...)`
- [ ] 3.4 运行 `dotnet publish MesdevReleaseTool.csproj -c Release -r win-x64 --self-contained false -o publish-native-ssh`
