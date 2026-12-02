# TrustNTE 项目长期笔记

## 用户明确的决定

### 自动关机功能（不处理）
- `Services/Fishing/FishingTaskEngine.cs:134`：自动钓鱼完成后会执行 `shutdown /s /t 60`（60 秒后关机），由 `Models/TaskConfigs/AutoFishingConfig.cs` 的 `ShutdownAfterFinish` 开关控制；`ViewModels/Pages/TaskModules/AutoFishingViewModel.cs:85` 用 `shutdown /a` 取消。
- 风险：配置失误或自动化异常可能触发非预期关机，影响用户其余工作。
- **用户已明确表示此项暂不处理、不需要修复。** 后续会话不要主动改动它；如涉及钓鱼模块改动需留意此行为但不要擅自修改。

### 版本号（不处理）
- `setup.iss:3` 默认 `0.0.11` 与 `TrustNTE.csproj` 的 `0.0.12` 不一致；用户表示下一个即将推送的版本会自行处理，不要改动。

### TrustNTE.Tests 命名约定
- 用户 2026-12-03 明确要求：测试项目全部 .cs 文件名以 Test/Tests 结尾，命名空间统一在 `TrustNTE.Tests.*` 下，避免与主项目类型冲突。新增测试辅助类时按此约定命名。
- 主项目 Assets 通过 `TrustNTE.Tests.csproj` 一条递归 `..\Assets\**\*` 规则全量复制到测试输出，新增资源目录无需再加规则。
