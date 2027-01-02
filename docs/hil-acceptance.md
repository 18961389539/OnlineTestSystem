# 真机 HIL 验收手册

> 适用：在真实台架（真实仪表 + 真实串口）上验收 OnlineTestSystem 的硬件链路。
> 工具：`tools/OnlineTestSystem.HilProbe`。只读探针 + 主程序真机启动检查。
> 验收记录存于 `artifacts/hil-acceptance/<批次>/`（`artifacts/` 不纳入 Git）。

---

## 1. 范围与安全边界

**覆盖**

- `config/communication.json` 加载与同步；串口存在性。
- 自动探测（5 台在役设备）与端口错配自动纠偏。
- 5 台设备的只读身份查询与连续只读采样（值域合理性、延迟、成功率）。
- 单设备断开 → 重连 → 恢复读数；COM2 共享总线（4I4D + ZWD415）引用计数隔离。
- 无设备端口上的有界失败（不挂死、不返回伪读数）。
- 退出后串口全部释放。
- 主程序真机启动：机器绑定、自动探测、启动零点校准、主窗口显示、错误日志、内存、界面截图。

**不覆盖（需现场确认后另行执行）**

- 点击「开始测试」及任何带载流程（会上电、驱动气缸、堵孔）。
- 任何 IO 输出 / 气缸 / 电源输出 / 写寄存器操作（如电源设定、协议参数写入、仪表清零）。
- 未启用/未配置设备：BDSWL（`enabled=false`，COM4）、SDD4040 转速（`EnableRpmSensor=false`）。

**安全说明**

- `OnlineTestSystem.HilProbe` 只调用只读查询（Modbus FC01/FC02/FC03/FC04、SCPI 查询、PA63000 读状态/频率/序列号）。
  唯一写操作是 218A 在连接握手时切换到 kPa —— 由 `HardwareManager.ApplySettingsAsync` 内部执行，与主程序启动完全一致。
- 主程序启动自带「启动零点校准」：**缩回 Y3/Y4/Y9/Y10 四路堵孔气缸** → 大气稳定判定 → 218A 模块清零。
  执行前确认台架处于安全状态（腔体通大气、气缸缩回方向无障碍）。探针本身不会动作气缸。
- 运行探针前必须**关闭主程序**（同一数据根只允许一个实例，串口独占）。

---

## 2. 前置条件与构建

- `online-test` 机器 6 个串口在线：`COM1`–`COM6`。
- `config/communication.json` 与台架接线一致（当前）：4I4D `COM2` 9600,8N1 从站 1；ZWD415 `COM2` 从站 2；
  218A `COM6` 9600,8N2；PSU `COM5` 9600 Modbus RTU；HEC-1110 `COM3` 9600；BDSWL `COM4` 停用。
- **SDK 路径**：PATH 上的 `C:\Program Files\dotnet\dotnet.exe` 没有 SDK；本机 SDK 8.0.428 位于
  `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`。SDK 8 不识别 `.slnx`，一律按 csproj 构建/测试。

```powershell
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"

# 主程序
dotnet build src\OnlineTestSystem.Wpf\OnlineTestSystem.Wpf.csproj -c Debug

# 探针
dotnet build tools\OnlineTestSystem.HilProbe\OnlineTestSystem.HilProbe.csproj -c Debug
```

---

## 3. 运行探针

```powershell
# 确认主程序已退出
Get-Process OnlineTestSystem* -ErrorAction SilentlyContinue

.\tools\OnlineTestSystem.HilProbe\bin\Debug\net8.0\OnlineTestSystem.HilProbe.exe `
  --config config\communication.json `
  --out artifacts\hil-acceptance\probe-<日期>
```

| 选项 | 默认 | 说明 |
| --- | --- | --- |
| `--config <path>` | `./config/communication.json` | 通信配置文件 |
| `--out <dir>` | `./artifacts/hil-acceptance/<时间戳>` | 输出目录（`results.json`、`frames.log`） |
| `--samples <n>` | `12` | 每台设备连续采样次数 |
| `--interval-ms <ms>` | `250` | 采样间隔 |
| `--skip-robustness` | 关 | 跳过重连 / 纠偏 / 离线检查 |
| `--help` | — | 用法 |

**输出**

- `results.json`：每项检查的状态/详情/耗时，`sections` 含探测摘要、运行期参数、设备身份、采样统计、重连、纠偏、离线场景。
- `frames.log`：探针全程串口收发帧与 `AUTO_DETECT` / 重连事件。
- 退出码：`0` 全部通过（允许 WARN/SKIP）；`1` 存在 FAIL；`2` 参数/配置错误。

**判定**

- `PASS`：符合预期；`FAIL`：不符合预期（退出码 1）；`WARN`：信息性异常（如读数越界、身份查询无响应）；
  `SKIP`：按选项跳过。

---

## 4. 检查项清单

| 编号 | 探针检查 ID | 判定标准 |
| --- | --- | --- |
| HIL-01 | `CFG-LOAD` | `communication.json` 通过校验并列出全部 6 条配置 |
| HIL-02 | `ENV-PORTS` | 所有启用设备端口存在；记录本机端口集合 |
| HIL-03 | `INIT-AUTODETECT` | 全部启用设备在预算内被自动探测命中；记录耗时与摘要 |
| HIL-04 | `INIT-CONNECT-ALL` | 全部启用设备 `IsConnected=true` 且连接错误为 0 |
| HIL-05 | `INIT-DISABLED-SKIPPED` | 停用设备未连接、不产生连接错误 |
| HIL-06 | `ID-218A` / `ID-HEC1110` | 218A `*IDN?`、固件、单位（kPa）；HEC-1110 序列号只读查询 |
| HIL-07 | `SAMPLE-<设备>` | `N/N` 成功；记录延迟均值/最大值与关键量均值/极值 |
| HIL-08 | `PLAUSIBLE-<设备>` | 读数在物理合理范围（压力 -20..2000 kPa、电压 0..300 V 等） |
| HIL-09 | `RECONNECT-<设备>` | 单设备断开后 `ReconnectAsync` 成功且恢复读数；ZWD415 断开时同口 4I4D 仍在线可读 |
| HIL-10 | `POST-RECONNECT-READ` | 全部重连后全量读取正常 |
| HIL-11 | `AUTOCORRECT-PORT` / `AUTOCORRECT-READ` | 故意把 218A、HEC-1110 配到空闲口 `COM1`，探测自动纠偏回 `COM6`/`COM3` 并连接可读 |
| HIL-12 | `OFFLINE-ZWD415` / `OFFLINE-218A` | 向空闲口 `COM1` 发只读请求：8 s 内返回 null 或明确异常，不返回伪读数、不挂死 |
| HIL-13 | `PORTS-RELEASED` | 探针释放后全部启用端口可重新打开 |
| APP-01 | 主程序启动 | 机器绑定有效；通信配置加载；5 台自动探测命中；StartupZero 摘要（缩回 Y3/Y4/Y9/Y10 → 大气基线 → 清零成功）；`Main window built/shown` 耗时；工作集；日志无 `[ERR]`/`[FTL]` |
| APP-02 | 真机界面 | 在线测试主页与「调试」页实拍：顶部设备状态条 5 台已连接 + BDSWL 未启用；读数面板显示真实读数 |

---

## 5. 主程序真机启动步骤（APP-01 / APP-02）

1. 关闭探针，确认无 `OnlineTestSystem*` 进程。
2. 记录日志文件当前长度：`C:\ProgramData\OnlineTestSystem\Logs\app-<日期>.log`。
3. 启动 `src\OnlineTestSystem.Wpf\bin\Debug\net8.0-windows\OnlineTestSystem.Wpf.exe`，等待约 12–15 s。
4. 从新增日志段核对（按顺序）：
   - `Data root: C:\ProgramData\OnlineTestSystem`
   - `Communication config loaded: ...\communication.json`
   - `Machine binding valid: MachineCode=... LicenseId=...`
   - 5 条 `AUTO_DETECT[...]` 命中（Io / Electric / Pressure / PowerSupply / AcPowerSource）
   - `[StartupZero] Retracted hole-blocking cylinders: Y3/Y4/Y9/Y10.`
   - `[StartupZero] Atmosphere baseline stable: ...`
   - `[StartupZero] Startup zero calibration succeeded: ...`
   - `Main window built in ... ms and shown in ... ms`
5. 统计新增日志段中 `[ERR]` / `[FTL]` 行数（预期 0；BDSWL 离线类提示除外）。
6. 记录进程工作集（启动后 / 浏览各页后）。
7. 实拍（`artifacts/hil-acceptance/<批次>/app-*.png`）：
   - 在线测试主页；
   - 「调试」页顶部（设备状态条：4I4D IO / 218A / BDSWL 未启用 / ZWD415 / PSU / HEC-1110）；
   - 点击「读取 IO 状态」（只读）后的 IO 状态；
   - 点击「读取电源」（只读）与「负压表」读数区域（滚轮下滚）。
8. 正常关闭主窗口（`CloseMainWindow()`），确认进程退出、日志无异常、串口释放（可再跑一次 `--skip-robustness` 或 `PORTS-RELEASED` 验证）。

---

## 6. 驱动 ↔ 设备 ↔ 测试覆盖矩阵

| 设备 | 端口 / 参数（communication.json） | 驱动 | 探针覆盖 | 主要单元测试 |
| --- | --- | --- | --- | --- |
| 4I4D IO 板 | COM2 9600,8N1 从站 1（与 ZWD415 共用 RS485 总线） | `HhcR4I4DController` | `INIT-*`、`SAMPLE-4I4D`、`RECONNECT-4I4D`、`RECONNECT-ZWD415`（同口仍在线） | `IoCardProtocolTests`、`SerialAutoDetectorTests` |
| ZWD415 电参 | COM2 9600,8N1 从站 2 | `Zwd415ElectricMeter`（+`Library`） | `SAMPLE-ZWD415`、`RECONNECT-ZWD415` | `Zwd415LibraryTests`、`SerialDriverProtocolTests` |
| CONST218A 压力表 | COM6 9600,8N2 SCPI | `Const218APressureMeter`（.Pressure/.System/.Scpi/.Datalogger） | `ID-218A`、`SAMPLE-218A`、`RECONNECT-218A`、`AUTOCORRECT-*`、`OFFLINE-218A` | `Const218AFullProtocolTests`、`Const218AZeroCalibrationTests`、`StartupZeroCalibrationTests` |
| 直流电源 PSU | COM5 9600,8N1 从站 1 Modbus RTU | `DcPowerSupply`（+`Library`） | `SAMPLE-PSU`、`RECONNECT-PSU` | `DcPowerSupplyLibraryTests`、`SerialDriverProtocolTests` |
| HEC-1110 变频电源 | COM3 9600,8N1 从站 1 | `Pa63000AcPowerSource`（+`Library`） | `ID-HEC1110`、`SAMPLE-HEC-1110`、`RECONNECT-HEC-1110`、`AUTOCORRECT-*` | `Pa63000LibraryTests`、`SerialDriverProtocolTests` |
| BDSWL 温湿度 | COM4（`enabled=false`，停用） | `BdswlTempHumiSensor` | `INIT-DISABLED-SKIPPED` | `SerialDriverProtocolTests`（BDSWL 用例） |
| SDD4040 转速 | 未配置（`EnableRpmSensor=false`） | `Sdd4040RpmMeter` | 不覆盖（未配置） | — |
| 共享总线机制 | COM2 | `SerialPortSharing` / `SerialPortChannel` | `RECONNECT-ZWD415`、`RECONNECT-4I4D`、`SAMPLE-4I4D`/`SAMPLE-ZWD415` | `SerialAutoDetectorTests`、`SerialReceiveBufferTests`、`SerialDriverProtocolTests` |
| 自动探测/纠偏 | 全部端口 | `SerialDeviceDetector` | `INIT-AUTODETECT`、`AUTOCORRECT-PORT` | `SerialAutoDetectorTests`、`HardwareManagerDetectionTests` |

---

## 7. 已知限制

- 探针不覆盖任何执行机构动作与带载测试；功率/电流读数在静态台架（空载、断电）下均为 0，仅验证采集链路与值域。
- HEC-1110 只读序列号返回 `16777215`（0xFFFFFF，设备默认/未编程值），不能作为唯一资产标识。
- `AUTOCORRECT-PORT` 会临时在内存中把 218A/HEC-1110 配到空闲口（`COM1`），只影响本次探针进程，不写数据库、不改 `communication.json`。
- 若 `COM1` 实际接有设备，`OFFLINE-*` 场景需改用其它空闲端口验证（探针自动选择第一个不在配置中的端口）。
