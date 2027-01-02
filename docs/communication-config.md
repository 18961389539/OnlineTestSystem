# 通信参数配置（communication.json）

工位的串口通信参数统一维护在仓库跟踪的 `config/communication.json`，构建时复制到程序输出目录。
应用每次启动都会读取该文件并把端口、转速启用开关与电源通讯协议同步到运行设置，因此：

- 换机、重装或清库后不需要手工重配串口；配置随代码一起走 Git。
- 修改通信参数请改 `config/communication.json` 后重新构建/启动。
- 设置页中的“自动识别”可用于排查现场端口变化；识别结果需在设置页保存才会写入数据库，但下次启动仍以 `communication.json` 为准。

## 当前台架映射

| 设备 | 配置键 | 端口 | 线路参数 | 从站/设备号 | 启用 |
| --- | --- | --- | --- | --- | --- |
| IO 板卡 4I4D | `4I4D` | COM2 | 9600, N, 8, 1 | 1 | 是（必选） |
| 电参数仪 ZWD415 | `ZWD415` | COM2 | 9600, N, 8, 1 | 2 | 是（必选） |
| 真空表 218A | `218A` | COM6 | 9600, N, 8, 2 | — | 是（必选） |
| 温湿度/气压 BDSWL | `BDSWL` | COM4 | 9600, N, 8, 1 | — | 是（必选） |
| 直流电源 PSU | `PSU` | COM5 | 9600, N, 8, 1 | 1（Modbus RTU） | 是（必选） |
| 变频电源 HEC-1110 | `HEC-1110`（兼容旧键 `PA63000`） | COM3 | 9600, N, 8, 1 | 1 | 是（必选） |

说明：

- **COM2 为共用总线**：4I4D（从站 1）与 ZWD415（从站 2）同为 Modbus RTU，线路参数一致、从站地址不同，允许挂在同一串口上；程序内部按物理端口共享收发通道并串行化每次请求。其它设备（218A、HEC-1110、SCPI 模式的电源）不支持共用端口。
- 禁止停用 `4I4D`、`ZWD415`、`218A`、`BDSWL`、`PSU`、`HEC-1110` 这六台常驻设备（现场无温湿度传感器时只是该设备离线，不影响未启用它的配方测试）。
- 两路电源（PSU 与 HEC-1110）为常驻设备，没有启用开关：程序始终探测、连接并监控它们；某次测试使用交流还是直流由配方决定，是否可用只取决于对应设备是否在线。
- 温湿度/气压传感器（BDSWL）同样为常驻设备，没有全局启用开关：是否参与测试由配方的「环境数据要求」决定——`RequireMeasured` / `RequireInRange` 启用环境仪表，`AllowFallback` 不启用、环境数据按默认值处理并标记。
- 字段校验规则：`port` 为 `COMx` 或 `/dev/...`；`baudRate > 0`；`parity` 取 `None/Odd/Even/Mark/Space`；`dataBits` 5–8；`stopBits` 取 `One/Two/OnePointFive`；`slaveAddress` 1–247；`protocol` 取 `ModbusRtu/Scpi`。
- 设备键既支持表中的物理设备名，也支持枚举名 `Io`、`Electric`、`Pressure`、`TempHumi`、`PowerSupply`、`AcPowerSource`。
