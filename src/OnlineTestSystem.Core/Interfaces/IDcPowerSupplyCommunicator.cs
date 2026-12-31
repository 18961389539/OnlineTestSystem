using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Interfaces;

/// <summary>
/// DX6200 系列数控直流电源完整通信能力（《User Manual of DX6200 Series Power Supply》）：
/// 在 <see cref="IPowerSupply"/> 基础控制之上补齐设定值回读、调节模式查询、1007/2014 状态位解码、
/// 2020 协议类型、2007 波特率、2000 设备地址、2021/2022 掉电保存与通用寄存器读写。
/// 寄存器读写类方法仅在 Modbus RTU 协议下可用（SCPI 未暴露对应指令）。
/// </summary>
public interface IDcPowerSupplyCommunicator : IPowerSupply
{
    // ── 两种协议通用 ──

    /// <summary>读设定值汇总（电压/电流基准、过压/过流保护值、输出开关）。</summary>
    Task<DcPowerSupplySetpoints?> ReadSetpointsAsync(CancellationToken ct = default);

    /// <summary>读当前调节模式（CV / CC）：SCPI 用 MEAS:OUTP:COND?，RTU 用 1007 状态位 1/2。</summary>
    Task<DcPowerSupplyRegulationMode?> ReadRegulationModeAsync(CancellationToken ct = default);

    /// <summary>单独设置过压保护值（SCPI: VOLT:PROT；RTU: 寄存器 2003）。</summary>
    Task<bool> SetOverVoltageAsync(double overVoltage, CancellationToken ct = default);

    /// <summary>单独设置过流保护值（SCPI: CURR:PROT；RTU: 寄存器 2005）。</summary>
    Task<bool> SetOverCurrentAsync(double overCurrent, CancellationToken ct = default);

    // ── Modbus RTU 状态/配置寄存器（SCPI 模式返回 null/false） ──

    /// <summary>读 1007 设备状态原始值。</summary>
    Task<ushort?> ReadDeviceStatusRawAsync(CancellationToken ct = default);

    /// <summary>读 1007 设备状态并完整解码（含位 3 外部控制）。</summary>
    Task<DcPowerSupplyDeviceStatus?> ReadDeviceStatusAsync(CancellationToken ct = default);

    /// <summary>读 2014 工作模式。</summary>
    Task<DcPowerSupplyOperatingMode?> ReadOperatingModeAsync(CancellationToken ct = default);

    /// <summary>写 2014 工作模式（过压/过流保护允许、量程、蜂鸣、上电输出方式）。</summary>
    Task<bool> SetOperatingModeAsync(DcPowerSupplyOperatingMode mode, CancellationToken ct = default);

    /// <summary>读 2000 设备地址。</summary>
    Task<int?> ReadDeviceAddressAsync(CancellationToken ct = default);

    /// <summary>写 2000 设备地址（1~247）；成功后同步 <c>SlaveAddress</c>。</summary>
    Task<bool> SetDeviceAddressAsync(byte address, CancellationToken ct = default);

    /// <summary>读 2007 波特率代码（0~4 → 9600~115200）。</summary>
    Task<int?> ReadBaudRateCodeAsync(CancellationToken ct = default);

    /// <summary>写 2007 波特率代码（0~4）；成功后同步 <c>BaudRate</c>，重新连接后生效。</summary>
    Task<bool> SetBaudRateCodeAsync(int code, CancellationToken ct = default);

    /// <summary>读 2020 协议类型（0 RTU / 65 SCPI）。</summary>
    Task<DcPowerSupplyProtocolCode?> ReadCommunicationProtocolAsync(CancellationToken ct = default);

    /// <summary>写 2020 协议类型；成功后同步驱动 <c>Protocol</c> 模式。</summary>
    Task<bool> SetCommunicationProtocolAsync(DcPowerSupplyProtocolCode protocol, CancellationToken ct = default);

    /// <summary>读 2021/2022 掉电保存的电压/电流基准。</summary>
    Task<DcPowerSupplySavedReferences?> ReadPowerDownSavedReferencesAsync(CancellationToken ct = default);

    /// <summary>写 2021/2022 掉电保存的电压/电流基准。</summary>
    Task<bool> SetPowerDownSavedReferencesAsync(double voltage, double current, CancellationToken ct = default);

    // ── 通用 Modbus 寄存器读写 ──

    /// <summary>FC04 读输入寄存器（测量值/状态，如 1000/1001/1007），count 1~20。</summary>
    Task<ushort[]?> ReadInputRegistersAsync(ushort address, ushort count, CancellationToken ct = default);

    /// <summary>FC03 读保持寄存器（配置区 2000~2022），count 1~20。</summary>
    Task<ushort[]?> ReadHoldingRegistersAsync(ushort address, ushort count, CancellationToken ct = default);

    /// <summary>FC10 写多个寄存器（1~20 个）。</summary>
    Task<bool> WriteRegistersAsync(ushort address, ushort[] values, CancellationToken ct = default);
}
