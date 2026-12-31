using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Interfaces;

/// <summary>
/// PA63000 系列变频电源完整 8 字节帧协议能力（操作码 0x30~0x36、0x4A、0x60~0x67）。
/// 在 <see cref="IAcPowerSource"/> 基础控制之上补齐设定值回读、输出状态原始/解码值与单项测量读取。
/// </summary>
public interface IPa63000Communicator : IAcPowerSource
{
    /// <summary>读 0x30 输出状态原始 4 字节值（低字节在前）。</summary>
    Task<uint?> ReadOutputStatusRawAsync(CancellationToken ct = default);

    /// <summary>读 0x30 输出状态并解码（电流过载 / 电源故障 / 高低档 / 是否输出）。</summary>
    Task<Pa63000OutputStatus?> ReadOutputStatusAsync(CancellationToken ct = default);

    /// <summary>读 0x31 目标频率（Hz，原始值 /10）。</summary>
    Task<double?> ReadTargetFrequencyAsync(CancellationToken ct = default);

    /// <summary>读 0x32 高档目标电压（V，原始值 /10）。</summary>
    Task<double?> ReadHighRangeVoltageAsync(CancellationToken ct = default);

    /// <summary>读 0x33 自动档目标电压（V，原始值 /10）。</summary>
    Task<double?> ReadAutoRangeVoltageAsync(CancellationToken ct = default);

    /// <summary>读 0x34 最大输出电流阈值（A，原始值 /1000）。</summary>
    Task<double?> ReadMaxCurrentAsync(CancellationToken ct = default);

    /// <summary>读 0x4A 设备序列号（4 字节）。</summary>
    new Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default);

    /// <summary>读单项测量量的原始 4 字节值（0x60~0x67）。</summary>
    Task<uint?> ReadMeasurementRawAsync(Pa63000MeasurementKind kind, CancellationToken ct = default);

    /// <summary>读单项测量量并按手册单位换算（V / A / VA / W / Hz / 功率因数）。</summary>
    Task<double?> ReadMeasurementAsync(Pa63000MeasurementKind kind, CancellationToken ct = default);

    /// <summary>软件复位（'X' 0x58，设备不返回响应）。</summary>
    Task<bool> SoftwareResetAsync(CancellationToken ct = default);
}
