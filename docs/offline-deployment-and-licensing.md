# 单机离线部署与授权手册

> 适用版本：单机单用户模式（无登录账号 / 无角色权限 / 无网络依赖）。
> 本文覆盖：程序安装、数据目录、机器码与离线授权签发、时钟回拨防护、升级保留清单、备份与常见授权故障排查。

---

## 1. 单机模式概览

- 启动后直接进入测试主界面，不再要求登录；操作记录与测试记录统一归属固定本机身份（`local`，界面显示为“本机”）。
- 无任何联网行为：数据全部保存在本机数据目录（SQLite + 本地文件），硬件通过本机串口访问。
- 首次启动前必须通过**离线签名授权校验**（`license.json`）；未授权会直接退出。
- 授权校验为**多点重复校验**：启动校验通过后，运行期间由周期巡检（默认 300 秒，可由 `MachineBinding:RecheckSeconds` 配置）、开始测试前、产品放行前、配置包导出/导入前分别再次执行真实校验；运行中授权失效会提示并退出。
- 发布包采用**单文件发布 + 原生 DLL 混合发布**：`OnlineTestSystem.Wpf.exe` 内含混淆后的托管程序集、第三方依赖与原生库（首次运行自解压到 `%TEMP%\.net\OnlineTestSystem.Wpf\`）；框架依赖单文件需要目标机安装 .NET 8 Desktop Runtime（自包含发布可免预装）。
- 单机模式仍保留原 `audit_entry` 表作为**本机变更记录**（配方历史、校准/设置变更等），不再有账号管理与审计哈希链界面。

---

## 2. 目录与文件

### 2.1 程序目录（建议只读）

存放发布产物：单文件主程序 `OnlineTestSystem.Wpf.exe`，以及外部配置/资源 `appsettings.json`、`communication.json`、`Report\IEC.xlsx`、`Report\ASTM.xlsx`、`LatoFont\`。
程序目录可以放在 `Program Files` 等只读位置，数据不会写到程序目录。`OnlineTestSystem.Native.dll` 与 SQLite 原生库已内嵌在单文件 exe 中，首次运行时自解压到 `%TEMP%\.net\OnlineTestSystem.Wpf\`（不要手动删除正在运行的解压目录）。

### 2.2 数据根目录（DataRoot）

由 `appsettings.json` 的 `Storage:DataRoot` 决定，默认：

```text
%ProgramData%\OnlineTestSystem
```

目录结构（由程序启动时自动创建）：

| 子目录/文件 | 用途 |
|---|---|
| `Database\OnlineTest.db` | SQLite 主库（WAL 模式，含 `-wal` / `-shm`） |
| `Logs\app-YYYYMMDD.log` | Serilog 运行日志 |
| `Exports\` | 导出文件、报告 PDF、标签、配置包备份、审计锚定等 |
| `Backups\` | 自动/手动数据库备份 |
| `Archives\` | 归档数据库 |
| `Journal\`、`Spool\`、`Pending\`、`TestRuns\` | 断电恢复用 Journal、原始数据暂存、待补存记录、测试运行归档 |
| `State\` | 维护状态、审计锚定等状态文件 |
| `license-state.json`、`State\license-clock.json` | 有效期授权时钟回拨/防篡改状态的多副本（首次成功校验后生成，绑定本机 HMAC） |
| `.instance.lock` | 单实例锁（同一个数据根只允许一个进程打开） |

> `Storage:AdoptLegacyData: true`（默认）时，首次升级到统一 DataRoot 会把旧布局（程序目录 `Data\`、LocalAppData 等）里的数据**复制**一份到新数据根，旧文件不删除。

### 2.3 license.json 查找顺序

由 `MachineBinding:LicensePath`（默认 `"license.json"`）与数据根共同决定：

1. **配置为绝对路径**：只认该路径，不再回退到其它位置（文件缺失直接报 `Missing`）。
2. **配置为空或相对路径**（默认即相对路径）：依次查找
   - 程序目录 + 配置值（默认：程序目录 `license.json`）
   - 程序目录 `license.json`
   - 数据根目录 `license.json`（默认 `%ProgramData%\OnlineTestSystem\license.json`）

返回第一个存在的文件。因此现场程序目录只读时，把 `license.json` 放到数据根目录即可，无需管理员权限改程序目录。
首次放好授权后，**程序启动日志**（`Logs\app-*.log`）会记录 `Machine binding valid: MachineCode=... LicensePath=...`。

> `license.json` 是按机器签发的部署产物，已在 `.gitignore` 中忽略，**不要提交到仓库，也不要打进发布包**。发版产物必须由部署步骤单独放置。

---

## 3. 首次部署流程

1. 把发布产物（不含 `license.json`）复制到目标机，例如 `C:\Program Files\OnlineTestSystem\`。
2. 在目标机上取机器码（程序运行中也可以执行，`--machine-code` 在实例锁之前处理）：
   ```powershell
   OnlineTestSystem.Wpf.exe --machine-code
   ```
   弹窗显示**强化后的 V3 机器码**（`XXXX-XXXX-XXXX-XXXX-XXXX`，5 组 4 位十六进制）。Ctrl+C 可复制对话框内容。
3. 把机器码发给发证方，用离线发证工具签发 `license.json`（见第 5 节）。
4. 将 `license.json` 放到以下任一位置：
   - 程序目录（有写权限时）；或
   - 数据根目录 `%ProgramData%\OnlineTestSystem\license.json`（推荐，尤其程序在 `Program Files` 时）。
5. 启动程序，确认进入主界面；在 `Logs\app-*.log` 中确认：
   - `Data root: ...`
   - `Machine binding valid: MachineCode=... LicenseId=... Holder=... Expires=...`

> 若目标机没有 `%ProgramData%\OnlineTestSystem` 的写权限，可先在 `appsettings.json` 中把 `Storage:DataRoot` 改为有写权限的本地固定路径（如 `D:\OnlineTestSystemData`），再放置 license。

---

## 4. 机器码说明（V1 / V2）

| 版本 | 计算因子 | 用途 |
|---|---|---|
| **V1**（旧） | Windows 安装 GUID (`MachineGuid`) + 系统盘卷序列号 | 兼容已签发的旧授权 |
| **V2**（旧） | V1 两个因子 + **SMBIOS（主板/虚拟机）UUID** | 兼容已签发的 V2 旧授权 |
| **V3**（新，推荐） | V2 全部因子 + **CPU 标识**（注册表 ProcessorNameString/Identifier）+ **SMBIOS BIOS 厂商/版本** + **整机厂商/型号/序列号** | 新授权统一使用；整盘克隆、换 CPU/主板/BIOS 后机器码都会变化 |

- V2 机器码 = `SHA-256(MachineGuid | 卷序列号 | SMBIOS UUID | OTS-MACHINE-V2)` 取前 80 bit，再格式化为 5 组 4 位十六进制。
- V3 机器码在 V2 基础上追加 CPU 标识、BIOS 厂商/版本、整机厂商/型号/序列号（去空白、统一大写后参与摘要），标记为 `OTS-MACHINE-V3`。
- 读不到有效 SMBIOS UUID 或 CPU 标识时，V3 **退回 V2**；V2 读不到 UUID 时退回 V1，不会阻止启动。
- 校验时本机会同时尝试 **V3、V2、V1 候选码**：已签发的 V1/V2 旧授权继续有效；用 `--machine-code` 新取的 V3 机器码签发的新授权绑定最强。`LicenseTool show` 会依次列出 V3 与不同的 V2/V1 旧码，便于核对旧授权归属。
- 以下情况机器码会变化，需要**重新签发**授权：
  - 重装 Windows 或格式化/更换系统盘（卷序列号、安装 GUID 变化）；
  - 更换主板（SMBIOS UUID 变化）；
  - 整盘克隆到另一台不同主板的机器（安装 GUID 与卷序列号相同，但 V2 因 UUID 不同而失效）。
- 虚拟机批量克隆时请确保每台虚拟机的 SMBIOS UUID 唯一（如 VMware/KVM 的“重新生成 MAC/UUID”），否则克隆虚拟机之间仍会共享同一机器码。
- 发证工具 `show` 会显示 V3 机器码，并同时列出（若不同的）V2 / V1 旧码，便于核对旧授权归属。

---

## 5. 离线授权签发

发证工具工程：`tools/OnlineTestSystem.LicenseTool`（**不随程序分发**，也不含私钥）。

```powershell
# 查看本机机器码并校验 license.json（默认在当前目录、%ProgramData%\OnlineTestSystem 查找）
dotnet run --project tools/OnlineTestSystem.LicenseTool -- show [license.json]

# 生成新的 ECDSA P-256 密钥对（私钥只保存在发证方；已存在时默认拒绝覆盖）
dotnet run --project tools/OnlineTestSystem.LicenseTool -- keygen D:\keys\ots-private-key.pem

# 签发（永久授权不传 --expires；--expires 为含当天有效的日期）
dotnet run --project tools/OnlineTestSystem.LicenseTool -- issue D:\keys\ots-private-key.pem XXXX-XXXX-XXXX-XXXX-XXXX --holder "Line-01" --out D:\licenses\line01-license.json --expires 2027-12-31

# 离线校验授权文件（可换用指定公钥）
dotnet run --project tools/OnlineTestSystem.LicenseTool -- verify D:\licenses\line01-license.json [--public-key public-key.pem]
```

**密钥与公钥管理**

- 私钥只保存在发证方离线介质中，绝不能提交仓库或随程序分发。当前程序内嵌公钥在 `src/OnlineTestSystem.Core/Services/MachineBinding.cs` 的 `MachineBindingVerifier.PublicKeyPem`。
- 私钥丢失或误删后无法再签发与现有程序内置公钥匹配的授权，只能生成新密钥对、替换程序内嵌公钥并**重新发布程序**；请至少保留一份离线加密备份与口令。
- `keygen` 默认拒绝覆盖已有私钥文件；确认要轮换密钥时必须显式加 `--force`，并重新发布内嵌公钥的新程序、为所有设备重签授权。
- 更换密钥对后：旧 `license.json` 全部失效（`InvalidSignature`），需先替换程序与公钥，再重新发证。

---

## 6. 有效期授权的时钟回拨与状态防篡改

仅对带有效期的授权（`--expires`）生效，永久授权（无 `ExpiresAt`）不受影响：

- 每次授权校验通过后，程序会把“见过的最大本机日期”写入**多处冗余副本**：
  1. 数据根目录 `license-state.json`；
  2. 数据根目录 `State\license-clock.json`；
  3. `%LOCALAPPDATA%\OnlineTestSystem\license-clock.json`；
  4. 当前用户注册表 `HKCU\Software\OnlineTestSystem\License` 的 `ClockState` 值。
- 状态内容使用**绑定本机 V3 机器码的 HMAC-SHA256** 防篡改（同时保留旧版静态盐 `Check` 字段，兼容旧版本读取与自动升级旧状态文件）。
- 读取时取所有有效副本中的**最大日期**：删除其中一份副本不会让记录日期倒退。
- 若任一状态副本存在但 JSON 损坏、校验值不符或 HMAC 不符，视为篡改：
  - 有效期授权直接拒绝，原因 `StateTampered`（界面提示并写日志）；
  - 永久授权不受影响。
- 若本机日期比记录日期**早超过 1 天**（容差用于时区、校时、跨日），视为时钟回拨：
  - 有效期授权直接拒绝，原因 `ClockRollback`（界面提示并写日志）；
  - 永久授权照常使用。
- 运行期间每次多点校验（周期巡检/开测/放行/配置包导出导入）都会重新读取状态并推进最大日期；运行中改系统时间也会被下一次校验拦截。
- 现场若因主板电池没电/系统时间被重置而触发该提示，**把 Windows 时间校正到正确日期后重试**即可。
- 边界说明：能同时清除全部副本（含注册表）并改程序的本机管理员仍可绕过，因此这是威慑级防护而非绝对防破解；现场防篡改应配合第 10 节的系统层手段（独立 Windows 账户、数据目录 ACL、BitLocker）。

---

## 7. 升级流程与保留清单

1. **升级前备份**：关闭程序后，整目录复制数据根 `%ProgramData%\OnlineTestSystem`（至少保留 `Database\`、`Exports\`、`Backups\`、`State\` 与 `license*.json`）。
2. **保留文件（不要删/覆盖）**：
   - 数据根目录全部内容（含 `license.json`、`license-state.json`、`State\license-clock.json`、数据库、日志、导出）；
   - 程序目录或数据目录的 `license.json`；
   - 现场修改过的 `appsettings.json`（`Storage:DataRoot`、`MachineBinding:LicensePath`、`Release:AllowExpiredCalibration`、`Monitor:*` 等）。发布包自带默认 `appsettings.json`，替换程序前请先备份现场版本并在升级后恢复/比对。
3. 用新版本发布产物替换程序目录（**确认发布包内没有夹带其它机器的 `license.json`**）。
4. 启动程序，确认登录页已消失（单机模式）、数据加载正常、配方/历史/质量数据完整；查看日志确认授权通过且数据库迁移无报错。
5. 机器硬件未变时**不需要重新申请授权**；若同时更换了系统盘/主板，参见第 4 节重新取机器码发证。

---

## 8. 备份与恢复建议

- 自动备份默认开启（运行设置 `AutoBackup=true`，间隔默认 24 小时，保留默认 14 份，目录默认 `DataRoot\Backups`，可在“设备运维/数据库维护”中调整）。备份使用 SQLite `VACUUM INTO` 生成一致性快照。
- 建议每月做一次“校验备份恢复”（只操作副本，不覆盖生产库），并把重要备份另存到独立磁盘/U 盘，避免与数据根同盘损坏。
- 恢复生产库前务必先备份当前库与 `State\`（审计锚定等）；恢复后程序需要重启。
- 单机断电恢复：启动时自动补存待补存记录并恢复 Journal 中的未完成测试，不自动驱动硬件；按界面提示检查测试台后再开始测试。

---

## 9. 常见授权/启动问题排查

| 现象/日志 | 可能原因 | 处理 |
|---|---|---|
| `Missing` | 程序目录与数据根目录都没有 `license.json`；或配置了不存在的绝对路径 | 按第 2.3 节顺序放置；检查 `MachineBinding:LicensePath` |
| `Malformed` | 文件不是合法 JSON/base64、被截断或读不出 | 重新拷贝/重新签发；确认文件编码未被改动 |
| `InvalidSignature` | 授权被改动，或签发私钥与程序内嵌公钥不匹配 | 用与当前程序公钥配对的私钥重签；或确认程序版本未混用 |
| `MachineMismatch` | 换了机器/主板/CPU/系统盘，或用了别的机器的 `license.json` | 在目标机重新执行 `--machine-code` 取 V3 码并重签；确认没有复制到别的机器的授权 |
| `Expired` | 有效期授权的到期日已过 | 重新签发并延长 `--expires` |
| `ClockRollback` | 系统日期比上次运行记录的日期早超过 1 天 | 校正 Windows 日期/时间后重试（永久授权不会触发） |
| `StateTampered` | 任一授权时钟状态副本被篡改/损坏 | 检查数据根 `license-state.json`、`State\license-clock.json`、`%LOCALAPPDATA%\OnlineTestSystem\license-clock.json` 与注册表 `HKCU\Software\OnlineTestSystem\License`；清理异常副本或联系管理员 |
| `UnsupportedVersion` | 授权格式版本高于当前程序支持 | 使用匹配版本的程序或发证工具 |
| 弹窗“Data directory is unavailable or not writable” | 数据根目录不可写/被占用/权限不足 | 修改 `Storage:DataRoot` 指向可写本地固定目录，或给数据目录授予写权限 |
| 弹窗“already running” | 同一个数据根已有一个进程在运行（跨 Windows 会话也生效） | 关闭已运行实例后等待旧进程退出（约 4 秒）再启动 |
| 启动直接退出、无弹窗或日志 | 检查 `Logs\app-*.log` 中的 `Machine binding rejected` / `Data root` 记录 | 按日志中的 `Reason` 与 `LicensePath` 处理 |

---

## 10. 离线安全边界与建议

- 应用内授权与时钟防护属于**威慑级**：能替换 exe、修改 `appsettings.json`、改数据库或同时改状态文件的本机管理员，理论上可绕过。
- 真正的现场防篡改依赖操作系统层：
  - 为设备建立专用 Windows 账户，测试程序使用标准用户运行；
  - 数据根目录（默认 `C:\ProgramData\OnlineTestSystem`）授予专用账户修改权限，限制其他账户写入；
  - 程序目录设为只读（`Program Files` 默认只读）；`appsettings.json` 与 `license.json` 建议只允许管理员修改；
  - 启用 BitLocker / 设备加密，禁用或管控 USB 存储，按需启用 kiosk/自动登录策略；
  - 发布 exe 使用代码签名证书签名，便于核对来源与完整性。
- 发证方私钥与离线备份必须与产线设备物理隔离保管。

---

## 11. 发版前检查清单

- [ ] 使用 `pwsh scripts\obfuscate.ps1` 生成单文件混淆发布包（见 `docs/release-obfuscation.md`），确认 `artifacts\obfuscated\` 只有一个 `OnlineTestSystem.Wpf.exe`（外加配置/模板/字体）且不含散落 `OnlineTestSystem.*.dll`、`*.pdb`、`Mapping.txt`。
- [ ] 确认 `native\OnlineTestSystem.Native\OnlineTestSystem.Native.dll` 为最新构建（必要时先运行 `native\OnlineTestSystem.Native\build.ps1`），单文件启动后 `%TEMP%\.net\OnlineTestSystem.Wpf\` 下能自解压出该原生库。
- [ ] 仓库 / 发布包中不含 `license.json` 与私钥文件（`git status` 无 `license.json`）。
- [ ] 发布包含最新的 `appsettings.json` 默认模板、`Report\IEC.xlsx`、`Report\ASTM.xlsx`。
- [ ] 内嵌公钥 (`MachineBindingVerifier.PublicKeyPem`) 与发证私钥配对；发证工具 `issue` 自检通过。
- [ ] 程序启动日志确认：`Data root`、`Machine binding valid`、`License watchdog started`。
- [ ] 已备份数据根、现场 `appsettings.json` 与 license；升级步骤写入交付单。
- [ ] 抽测：`--machine-code` 弹窗显示 V3 机器码；无授权/错授权时给出明确原因；运行中移除授权文件后周期巡检能拒绝并提示退出。
