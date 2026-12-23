# PlantU.WIPM 旧 DLL 进入发布 ZIP 的调查与修复

## 结论与证据范围

配置没有排除 PlantU.WIPM，自动生成日志也确认它参与了重新生成。问题在于发布工具只读取主程序的输出目录，而该目录中的 WIPM 副本可能早于本轮模块生成。

用户后来手动生成 WIPM 并复制到 ZIP。现存 11:28 的模块 DLL 和 ZIP 是手工修复后的文件，不能用于证明原始自动打包结果正确；原始错误 ZIP 已被覆盖，无法直接做原包内容的哈希比对。以下结构缺陷及自动生成顺序与用户现象吻合。

## 手工操作前的自动生成记录

路径均以 `publish-packages/PlantUMESReleaseConsole_V1.0.2` 为基准：

- `Config/prd/release.config:22`：buildOutputDir 为 PlantUMesClient/bin/Debug。
- `Config/prd/release.config:42`：PlantU.WIPM.dll 是默认替换文件。
- `Config/prd/release.config:45`：忽略模块列表仅有 Chart、UDC、Installation、UpgradeMsg。
- `log/build_frontend_20261014.log:2301`：主程序完成输出。
- `log/build_frontend_20261014.log:2302`：WIPM 输出到 PlantU.WIPM/bin/Debug/PlantU.WIPM.dll。
- `log/build_frontend_20261014.log:2305`：WIPM 的生成后复制操作。
- `log/build_frontend_20261014.log:2307`：该轮生成汇总成功 20、失败 0。
- `log/release_20261014.log:3077`：自动前端生成结束时间 11:07:38。
- `log/release_20261014.log:3142`：11:10:06 自动完成替换生成。

## 原因

主程序项目 `D:/work-space/wwdz/code/mesprd/client/MESClient/PlantUMesClient/PlantUMesClient.csproj:181` 对 WIPM 使用 DLL 引用，HintPath 指向 ../../Components/PlantU.WIPM.dll，没有 WIPM 的工程依赖。

WIPM 项目自己的产物在 bin/Debug；它的 PostBuildEvent（PlantU.WIPM.csproj:1428）只把该 DLL 复制到 Components。解决方案以 /m 并行重新生成，主程序可能先复制 Components 中的上一版 WIPM 到自己的 bin/Debug，随后 WIPM 才更新 Components。主程序目录中的旧副本不会因此自动更新。

发布工具原 GetFrontendReplaceCandidates 只枚举 buildOutputDir 的 DLL/EXE，未核对本轮各项目主产物，因此可能将旧副本替换进服务器 ZIP。后续生成日志中完成顺序反转，说明依赖图允许不同完成顺序。

## 修复

Release/ReleasePipeline.cs 在 MSBuild 成功后，收集当前调用的真实 `项目 -> 产物路径` 输出，校验全部参与生成的 C# 项目的主产物，再统一同步到 buildOutputDir。只同步主产物，现有依赖库和文件选择逻辑保留。

- 使用实际产物文件名：例如 CUST.WAFM 生成 PlantU.WAFM.dll。
- 缺少生成输出、产物不存在、同名主产物冲突时终止，不静默沿用旧 DLL。
- 同步在全部校验通过后执行，记录项目名、源路径与目标路径。
- 保留现有解决方案和项目引用；直接把 CUST.WAFM 的 WIPM DLL 引用改为工程引用会与 WIPM -> CUST.WAFM 形成循环。

## 验证与使用

使用真实 MSBuild 15 的临时解决方案复现，修复前候选内容为 OLD WIPM/OLD WAFM，修复后为 NEW WIPM/NEW WAFM。7 项专项测试通过，包括实际 ZIP 内的 WIPM 内容、依赖与忽略模块保留、缺失产物与文件名冲突拒绝。原有 LogExtractionTests 通过，Release 构建 0 警告、0 错误。没有执行实际 MES 编译、数据库更新或远程发版。

独立修复包目录为 `publish-packages/PlantUMESReleaseConsole_V1.0.2_WIPM_Fix`，程序集版本仍为 1.0.2.0，以目录名区分本次修复；复制原 V1.0.2 的 Config，配置文件内容保持一致。关闭旧发布工具，运行修复目录的 PlantUMESReleaseConsole.exe，重新执行“1 编译打包 → 2 替换生成”。前端日志中应出现 `前端主产物同步: PlantU.WIPM: ...`。

原 V1.0.2、日志和用户手工修复的产物均保留。源码修改前备份位于 diagnostics/20261014-wipm-fix/before。
