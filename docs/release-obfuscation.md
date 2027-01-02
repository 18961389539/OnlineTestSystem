# 发布混淆、单文件与混合发布说明

> 适用范围：`OnlineTestSystem` 单机发布版本。
> 工具链：Obfuscar 2.2.50（命名混淆/字符串加密）+ 内置 ConfuserEx（neo-ConfuserEx v2.0.0，运行时保护）+ 原生计算库 `OnlineTestSystem.Native.dll` + `PublishSingleFile` 单文件发布。

## 1. 一键生成单文件混淆发布包

```powershell
# 默认：框架依赖单文件（目标机需安装 .NET 8 Desktop Runtime）
pwsh scripts\obfuscate.ps1

# 自包含单文件（运行时与 WPF 一并打进 exe，体积明显更大，目标机无需预装 .NET）
pwsh scripts\obfuscate.ps1 -SelfContained
```

脚本执行流程：

1. `dotnet build -c Release -r win-x64` 构建 WPF 主程序（连带 Core / Data / Hardware）与原生库；
2. 按仓库根目录 `obfuscar.xml` 用 Obfuscar 混淆 4 个自有程序集：
   - 重命名 internal/private 类型、方法、属性、字段、事件；
   - 加密字符串常量；
3. 按仓库根目录 `confuser.crproj` 用 `tools\ConfuserEx\Confuser.CLI.exe` 叠加运行时保护：
   - `anti debug` 反调试
   - `constants` 常量二次加密
   - `ctrl flow` 控制流混淆
   - `ref proxy` 方法引用代理
4. 把保护后的 Core/Data/Hardware/Wpf 程序集注入发布输入，`dotnet publish -p:PublishSingleFile=true` 打包为单个 `OnlineTestSystem.Wpf.exe`：
   - 托管程序集、第三方 NuGet 依赖全部打进 exe；
   - 原生库（`OnlineTestSystem.Native.dll`、SQLite `e_sqlite3.dll` 等）通过 `IncludeNativeLibrariesForSelfExtract=true` 打进 exe，首次运行时自解压到 `%TEMP%\.net\OnlineTestSystem.Wpf\`；
5. 把 `appsettings.json`、`communication.json`、`Report\*.xlsx`、`LatoFont\` 复制到 `artifacts\obfuscated\`（保持外部可配置/可替换）；
6. 自动剔除 `*.pdb`、`license.json` 与 `Mapping.txt`，并做泄漏自检。

可选参数：

| 参数 | 默认值 | 说明 |
|---|---|---|
| `-Configuration` | `Release` | 构建配置，混淆发布不要用 Debug |
| `-OutputDir` | `artifacts\obfuscated` | 最终可部署目录 |
| `-MappingDir` | `artifacts\obfuscated-mapping` | 名称映射输出目录 |
| `-Runtime` | `win-x64` | 发布 RID |
| `-SelfContained` | 关闭 | 自包含单文件（带运行时） |
| `-NoSingleFile` | 关闭 | 输出普通目录布局（散落 DLL），用于排错/对比或启用 anti dump/anti tamper |
| `-SkipBuild` | 关闭 | 跳过构建，复用现有 RID 构建输出 |
| `-SkipConfuserEx` | 关闭 | 只跑 Obfuscar，跳过 ConfuserEx，仅用于排错/对比 |

> `artifacts\obfuscated-mapping\Mapping.txt` 记录了“原始名称 → 混淆名称”的完整映射，**只留在内部用于排查崩溃堆栈，严禁随发布包外发**。
>
> 部署时仍需按《单机离线部署与授权手册》为每台机器单独放置 `license.json`（发布包默认不含授权文件）。
>
> 若将来引入代码签名，必须对**最终混淆产物/单文件 exe** 签名（在混淆与单文件打包之后）。

## 2. Obfuscar 策略（`obfuscar.xml`）

| 设置 | 值 | 作用 |
|---|---|---|
| `KeepPublicApi` | `true` | 保留公共类型/公共成员原名 |
| `HidePrivateApi` | `true` | 重命名 internal/private 类型、方法、属性、字段、事件 |
| `HideStrings` | `true` | 加密 IL 中的字符串常量 |
| `OptimizeMethods` | `true` | 方法体做轻量控制流优化 |
| `SuppressIldasm` | `true` | 给程序集加 `SuppressIldasmAttribute` |

**为什么公共 API 不重命名**：本程序是 WPF + EF Core + System.Text.Json 组合，以下位置按“名字字符串”在运行时查找成员，改公共名会直接破坏功能：

- WPF XAML 的 `{Binding ...}` 路径、`x:Static`、`StaticResource` 类型；
- EF Core 实体属性 → 数据库列名映射；
- System.Text.Json / `JsonStringEnumConverter` 序列化的属性名与枚举名（配置包、配方、日志、授权文件等）；
- 既有 `license.json` 的载荷格式与签名校验。

**必须显式跳过的非公共类型**（已写入 `obfuscar.xml` 对应 `<Module>` 内，均带 `skipMethods/skipFields/skipProperties/skipEvents="true"`）：

- `MachineLicenseCodec/Envelope`、`LicenseClockGuard/ClockStateFile`（授权文件与时钟状态的固定 JSON 结构）；
- `LegacyCalibrationDefaults/LegacyHolesDto`、`SpcStateStore/JournalEntry`；
- `MainWindow/WindowPlacement`、`HistoryPageView/HistoryColumnState`、`HistoryGridLayout`、`ModelSettingsPageView/RecipeViewPreferences`、`CalibrationViewModel/SnapshotDto`（界面偏好/快照 JSON）；
- `*AnonymousType*`：`JsonSerializer.Serialize(new { ... })` 的匿名类型属性名就是 JSON 键名，全部跳过。

## 3. ConfuserEx 策略（`confuser.crproj` + `tools\ConfuserEx\`）

- 工具来源：<https://github.com/XenocodeRCE/neo-ConfuserEx> `v2.0.0`（MIT）。为兼容本地 .NET 8 SDK 及本项目 WPF 资源，做了两处最小构建调整，详见 `tools\ConfuserEx\README.md`。
- ConfuserEx 的 `rename` **不启用**（命名混淆统一交给 Obfuscar，避免两套重命名规则互相干扰）。
- 固定随机种子 `OTS-2027`，便于重复构建对比。
- **单文件兼容性**：`anti dump` 与 `anti tamper` 在单文件捆绑（程序集从内存加载、无独立磁盘 DLL）下模块初始化器会抛 `InvalidProgramException` / `AccessViolationException`，因此 `confuser.crproj` 默认关闭这两项，仅启用 `anti debug`、`constants`、`ctrl flow`、`ref proxy`（已实测单文件可正常启动运行）。
- 若改用 `-NoSingleFile` 普通目录布局，可按需取消 `confuser.crproj` 中 `anti dump` / `anti tamper` 的注释并回归测试。
- 修改保护项：编辑 `confuser.crproj` 中 `<protection>` 列表；遇到杀毒软件误报或运行时兼容问题时逐项注释定位。

### 维护注意

> **新增代码时**：如果有新的 `private` / `internal` 类型会被 `System.Text.Json` 读写、或通过反射/字符串按名称访问，必须在 `obfuscar.xml` 中对应程序集的 `<Module>` 内加一条 `SkipType`（并带上四个 skip 属性）。
>
> 另注意：Obfuscar 的 `SkipType` 等规则必须写在 `<Module>` 元素内部才生效；嵌套类型用 `/` 分隔（如 `Ns.Outer/Inner`）。

## 4. 原生 DLL 与混合发布

- 源码与构建脚本：`native\OnlineTestSystem.Native\`（C 源码 + `build.ps1`，使用 clang/lld-link 以 `/nodefaultlib` 生成无 CRT 依赖的 x64 DLL；无本地工具链时脚本自动从 NuGet 拉取 LLVM 工具链）。
- 已迁移到原生层的核心公式（`OnlineTestSystem.Core.Services.NativeAirPara`）：
  - `ComputeFlowLps`（IEC/GB B 法孔板风量）
  - `ResolveAstmK1`（ASTM F558-21 表 1 孔板流量系数）
  - `ComputeAstmFlowLps`、`ComputeAstmP2W`、`RecomputeEta`
- 托管侧 `AirParaCalculator` 对应方法改为直接 P/Invoke `OnlineTestSystem.Native.dll`（无托管回退，缺失原生库会直接报错，防止绕过原生实现）。
- 混合发布：普通构建时 `OnlineTestSystem.Native.dll` 随引用项目复制到输出目录；单文件发布时通过 `IncludeNativeLibrariesForSelfExtract` 打进 exe 并在启动时自解压。
- 重建原生库：
  ```powershell
  pwsh native\OnlineTestSystem.Native\build.ps1
  ```

## 5. 验证清单

发布前至少确认：

- [ ] `artifacts\obfuscated\` 下为单个 `OnlineTestSystem.Wpf.exe`（加 `appsettings.json`、`communication.json`、`Report\`、`LatoFont\`），无散落的 `OnlineTestSystem.*.dll`、`*.pdb`、`license.json`、`Mapping.txt`；
- [ ] 放入本机 `license.json` 后能启动进入主界面，日志有 `Machine binding valid`、`License watchdog started` 且无 `[ERR]`；
- [ ] 主界面配方、实时电参、历史记录/质量统计页面显示正常（验证 EF Core 与 JSON 反序列化）；
- [ ] 触发一次空气参数计算（如开始测试流程/校准预览）确认原生公式正常（也可运行 `OnlineTestSystem.Tests` 中 `AirParaCalculatorTests`）；
- [ ] 授权丢错文件/换机/过期/时钟回拨/状态副本被改时按对应原因拒绝；
- [ ] 运行中删除/替换 `license.json`，周期巡检（默认 300 秒，可配 `MachineBinding:RecheckSeconds`）与关键操作闸门会拒绝并提示退出；
- [ ] `Mapping.txt` 未进入任何对外压缩包/共享目录。

## 6. 能力边界

当前组合（Obfuscar 重命名 + 字符串加密 + ConfuserEx 反调试/控制流/引用代理/常量二次加密 + 原生核心公式 + 单文件打包 + 多点授权校验/多副本 HMAC 时钟状态 + V3 机器码）已明显提高静态分析、动态调试和授权绕过成本，但不是绝对防破解：

- 公共类型与公共成员名称仍可从元数据看到（受 WPF/EF/JSON 约束）；
- 单文件模式为兼容性关闭了 ConfuserEx 的 `anti dump` / `anti tamper`；需要这两项时改用 `-NoSingleFile` 并回归测试；
- 反调试在极少数安全软件或特殊系统环境下可能产生误报，需在产线镜像上回归验证；
- 授权与状态防护仍是离线威慑级，现场防篡改仍应依赖操作系统层手段（专用账户、目录 ACL、只读程序目录、BitLocker、代码签名）；
- 若需要更强的防反编译/防内存修改，需要评估商业混淆器（.NET Reactor、VMProtect、Themida 等）或硬件加密狗/服务端关键逻辑。
