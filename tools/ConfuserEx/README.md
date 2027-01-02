# ConfuserEx（neo-ConfuserEx）内置 CLI

本目录是发布混淆流程使用的 ConfuserEx 命令行工具（.NET 8 构建），供 `scripts/obfuscate.ps1` 调用，不随产品发布包分发。

- 上游项目：<https://github.com/XenocodeRCE/neo-ConfuserEx>
- 版本：`v2.0.0`（commit `80fe9f2`，2026-12-31）
- 许可证：MIT（见 `LICENSE.txt`）
- 依赖：`dnlib 5.0.0`（NuGet）、.NET 8 运行时

## 为本地构建做的最小改动

上游 v2.0.0 只提供 `.NET 10` / `.NET Framework 4.x` 目标且未随 Release 提供二进制，本目录二进制按其源码做了以下最小调整后用 .NET 8 SDK 构建：

1. 工具工程目标框架由 `net40;net10.0` 改为 `net8.0`（`Confuser.Runtime` 仍为 `net20`），`dnlib` 改用 NuGet 5.0.0 包引用。
2. `Confuser.Renamer/BAML/BAMLAnalyzer.cs`：
   - 解析 `ResourceDictionary Source` 相对 URI 时改用普通 `http://localhost/` 作为基址（CLI 进程未注册 WPF 的 `pack://` 协议，原实现会抛 `UriFormatException`）；
   - `ProcessConverter` 在 `ResolveType` 返回 null 时直接返回，避免非 WPF 分析场景空引用。

当前发布配置不启用 ConfuserEx 的 `rename`（命名混淆由 Obfuscar 负责），上述 BAML 分析仅用于保护流程兼容性。升级上游版本时请重新套用这两处修改并回归测试。
