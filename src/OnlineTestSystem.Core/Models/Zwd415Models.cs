namespace OnlineTestSystem.Core.Models;

// 青智 ZWD414B / ZWD415 / ZWD416 单相电量变送器通信模型
// 依据《ZWD414B-ZWD415-ZWD416 寄存器地址 V1.03》与《综合电量变送器使用说明书 V4.1》。

/// <summary>仪表测量模式（寄存器 0x1F60，ZWD415/416 V1.90+）：AC 交流分量 / DC 直流分量 / RMS 真有效值。</summary>
public enum Zwd415MeasurementMode
{
    Ac = 0,
    Dc = 1,
    Rms = 2
}

/// <summary>报警/模拟量输出对象（寄存器 0x1F80 / 0x1F82，32 位长整型位标志）。</summary>
[Flags]
public enum Zwd415AlarmTarget
{
    None = 0x00,
    Voltage = 0x01,
    Current = 0x02,
    ActivePower = 0x04,
    PowerFactor = 0x08,
    Frequency = 0x10
}

/// <summary>电能命令（寄存器 0x1F55 写入值）。</summary>
public enum Zwd415EnergyCommand
{
    /// <summary>1：启动电能累计。</summary>
    Start = 1,
    /// <summary>2：停止电能数据累计。</summary>
    Stop = 2,
    /// <summary>3：清除累计的电能及时间。</summary>
    Clear = 3
}

/// <summary>基本数据单元（0x1000~0x1008）：电压 V、电流 A、有功功率 W、功率因数、频率 Hz。</summary>
public sealed record Zwd415BasicMeasurement(
    double Voltage,
    double Current,
    double ActivePower,
    double PowerFactor,
    double Frequency);

/// <summary>附加数据单元：无功功率 Var（0x100A）、有功电能 Wh（0x100E）、累计时间 min（0x1010）。</summary>
public sealed record Zwd415ExtraMeasurement(
    double ReactivePower,
    double ActiveEnergyWh,
    double AccumulatedMinutes);

/// <summary>ZWD415/416 V1.90 版及以上的交直流分量（0x1030~0x103A）。</summary>
public sealed record Zwd415WaveformComponents(
    double VoltageAc,
    double VoltageDc,
    double VoltageRms,
    double CurrentAc,
    double CurrentDc,
    double CurrentRms);

/// <summary>一次完整读取结果：基本 + 附加 + 可选交直流分量（旧固件不支持分量为 null）。</summary>
public sealed record Zwd415Readings(
    double Voltage,
    double Current,
    double ActivePower,
    double PowerFactor,
    double Frequency,
    double ReactivePower,
    double ActiveEnergyWh,
    double AccumulatedMinutes,
    Zwd415WaveformComponents? Waveform = null)
{
    public Zwd415BasicMeasurement Basic => new(Voltage, Current, ActivePower, PowerFactor, Frequency);

    public Zwd415ExtraMeasurement Extra => new(ReactivePower, ActiveEnergyWh, AccumulatedMinutes);
}

/// <summary>上限/下限一对浮点值（报警上下限或 DA 上下限）。</summary>
public sealed record Zwd415Limits(double High, double Low);

/// <summary>电压/电流倍率（PT/CT 倍率，寄存器 0x1F00 / 0x1F02）。</summary>
public sealed record Zwd415Ratios(double VoltageRatio, double CurrentRatio);

/// <summary>仪表配置寄存器汇总（<see cref="Interfaces.IZwd415Communicator.ReadConfigurationAsync"/>）。</summary>
public sealed record Zwd415Configuration(
    Zwd415Limits AlarmLimits,
    Zwd415Limits? AnalogOutputLimits,
    Zwd415Ratios Ratios,
    int CommunicationAddress,
    int BaudRateCode,
    bool ZeroAlarmEnabled,
    bool EnergyAccumulating,
    int AlarmDelay,
    Zwd415AlarmTarget AlarmObject,
    Zwd415AlarmTarget? AnalogOutputObject,
    Zwd415MeasurementMode MeasurementMode);
