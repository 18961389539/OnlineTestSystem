using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Interfaces;

/// <summary>
/// 青智 ZWD414B / ZWD415 / ZWD416 单相电量变送器完整 Modbus-RTU 能力
/// （依据《ZWD414B-ZWD415-ZWD416 寄存器地址 V1.03》与《综合电量变送器使用说明书 V4.1》）。
/// 在引擎所需的 <see cref="IElectricMeter"/> 之上补全全部数据单元、配置寄存器与通用寄存器读写。
/// </summary>
public interface IZwd415Communicator : IElectricMeter
{
    // ── 测量数据（IEEE-754 大端浮点，读功能码 0x03）──

    /// <summary>读一次完整测量：基本+附加+可选交直流分量（旧固件不支持分量时为 null 字段）。</summary>
    Task<Zwd415Readings?> ReadAllAsync(CancellationToken ct = default);

    /// <summary>读基本数据单元 0x1000~0x1008：电压、电流、有功功率、功率因数、频率。</summary>
    Task<Zwd415BasicMeasurement?> ReadBasicAsync(CancellationToken ct = default);

    /// <summary>读附加数据单元：无功功率（0x100A）、有功电能 Wh（0x100E）、累计时间 min（0x1010）。</summary>
    Task<Zwd415ExtraMeasurement?> ReadExtraAsync(CancellationToken ct = default);

    /// <summary>读 ZWD415/416 V1.90+ 的电压/电流 AC、DC、RMS 分量（0x1030~0x103A）；旧固件返回 null。</summary>
    Task<Zwd415WaveformComponents?> ReadWaveformComponentsAsync(CancellationToken ct = default);

    // ── 配置汇总 ──

    /// <summary>
    /// 读取全部配置寄存器（报警/DA 上下限、倍率、地址、波特率、电能状态、报警延时、对象与测量模式）。
    /// 模拟量输出（DA）为选配件：本机未选配时仍返回其余配置，DA 上下限/对象字段为 null。
    /// </summary>
    Task<Zwd415Configuration?> ReadConfigurationAsync(CancellationToken ct = default);

    // ── 报警上下限（0x1900 / 0x1902）与 DA 上下限（0x1A00 / 0x1A02）──

    Task<Zwd415Limits?> ReadAlarmLimitsAsync(CancellationToken ct = default);
    Task<bool> SetAlarmLimitsAsync(double high, double low, CancellationToken ct = default);

    Task<Zwd415Limits?> ReadAnalogOutputLimitsAsync(CancellationToken ct = default);
    Task<bool> SetAnalogOutputLimitsAsync(double high, double low, CancellationToken ct = default);

    // ── 电压/电流倍率（0x1F00 / 0x1F02）──

    Task<Zwd415Ratios?> ReadRatiosAsync(CancellationToken ct = default);
    Task<bool> SetVoltageRatioAsync(double ratio, CancellationToken ct = default);
    Task<bool> SetCurrentRatioAsync(double ratio, CancellationToken ct = default);

    // ── 通信参数（0x1F51 / 0x1F52）──

    Task<int?> ReadCommunicationAddressAsync(CancellationToken ct = default);
    /// <summary>写通信地址（1~255）；修改后仪表立即按新地址应答，需同步更新 <c>SlaveAddress</c>。</summary>
    Task<bool> SetCommunicationAddressAsync(int address, CancellationToken ct = default);

    Task<int?> ReadBaudRateCodeAsync(CancellationToken ct = default);
    /// <summary>写波特率代码（0~7：300/600/1200/2400/4800/9600/19200/38400）。</summary>
    Task<bool> SetBaudRateCodeAsync(int code, CancellationToken ct = default);

    // ── 报警控制与输出对象 ──

    /// <summary>零点报警允许（0x1F53）：0 不允许，非零允许。</summary>
    Task<bool?> ReadZeroAlarmEnabledAsync(CancellationToken ct = default);
    Task<bool> SetZeroAlarmEnabledAsync(bool enabled, CancellationToken ct = default);

    /// <summary>报警延时（0x1F56）。</summary>
    Task<int?> ReadAlarmDelayAsync(CancellationToken ct = default);
    Task<bool> SetAlarmDelayAsync(int delay, CancellationToken ct = default);

    /// <summary>报警对象（0x1F80，32 位长整型位标志）。</summary>
    Task<Zwd415AlarmTarget?> ReadAlarmObjectAsync(CancellationToken ct = default);
    Task<bool> SetAlarmObjectAsync(Zwd415AlarmTarget target, CancellationToken ct = default);

    /// <summary>模拟量输出对象（0x1F82，32 位长整型位标志）。</summary>
    Task<Zwd415AlarmTarget?> ReadAnalogOutputObjectAsync(CancellationToken ct = default);
    Task<bool> SetAnalogOutputObjectAsync(Zwd415AlarmTarget target, CancellationToken ct = default);

    // ── 电能累计（0x1F55）──

    /// <summary>读取电能累计状态（0 停止 / 1 累计中）。</summary>
    Task<bool?> ReadEnergyAccumulatingAsync(CancellationToken ct = default);
    /// <summary>下发 1 启动 / 2 停止 / 3 清除累计电能及时间。</summary>
    Task<bool> SendEnergyCommandAsync(Zwd415EnergyCommand command, CancellationToken ct = default);

    // ── 测量模式（0x1F60，仅 ZWD415/416 V1.90+）──

    Task<Zwd415MeasurementMode?> ReadMeasurementModeAsync(CancellationToken ct = default);
    Task<bool> SetMeasurementModeAsync(Zwd415MeasurementMode mode, CancellationToken ct = default);

    // ── 通用 Modbus 寄存器读写（手册未建模的扩展寄存器用）──

    /// <summary>FC03 读保持寄存器，地址为协议地址（如 0x1000），count 1~125。</summary>
    Task<ushort[]?> ReadHoldingRegistersAsync(ushort startAddress, ushort count, CancellationToken ct = default);

    /// <summary>FC10 写多个寄存器，values 1~20 个。</summary>
    Task<bool> WriteRegistersAsync(ushort startAddress, ushort[] values, CancellationToken ct = default);
}
