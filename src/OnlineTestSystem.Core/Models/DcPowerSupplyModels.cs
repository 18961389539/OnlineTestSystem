namespace OnlineTestSystem.Core.Models;

// DX6200 系列数控直流电源（6206/6209/6210/6218/6236/6260/6275/6290/62120/62150）通信模型
// 依据《User Manual of DX6200 Series Power Supply》寄存器表与 SCPI 指令集。

/// <summary>寄存器 2020 协议类型：0 = Modbus RTU（默认），65 = SCPI。</summary>
public enum DcPowerSupplyProtocolCode
{
    ModbusRtu = 0,
    Scpi = 65
}

/// <summary>电源当前调节模式（CV 恒压 / CC 恒流）。</summary>
public enum DcPowerSupplyRegulationMode
{
    ConstantVoltage,
    ConstantCurrent
}

/// <summary>寄存器 1007 设备状态完整解码（含位 3 外部控制，旧 <see cref="PowerSupplyReading"/> 未覆盖）。</summary>
public sealed record DcPowerSupplyDeviceStatus(
    ushort Raw,
    bool IsOutputOn,
    bool IsConstantCurrent,
    bool IsConstantVoltage,
    bool IsExternalControl,
    bool IsOverTemperature,
    bool IsOverCurrent,
    bool IsOverVoltage,
    bool IsFault)
{
    public static DcPowerSupplyDeviceStatus Decode(ushort raw) => new(
        raw,
        IsOutputOn: (raw & 0x0001) != 0,
        IsConstantCurrent: (raw & 0x0002) != 0,
        IsConstantVoltage: (raw & 0x0004) != 0,
        IsExternalControl: (raw & 0x0008) != 0,
        IsOverTemperature: (raw & 0x0010) != 0,
        IsOverCurrent: (raw & 0x0020) != 0,
        IsOverVoltage: (raw & 0x0040) != 0,
        IsFault: (raw & 0x8000) != 0);
}

/// <summary>
/// 寄存器 2014 工作模式：
/// 位 0 过压保护允许、位 2 过流保护允许、位 10 低量程(1)/高量程(0)、位 11 异常蜂鸣、
/// 位 12~13 上电/启动输出方式（0 启动无输出；3 全输出，手册原文 "Start without Output(0) / Full Output after All 1(1)"）。
/// </summary>
public sealed record DcPowerSupplyOperatingMode(
    bool OverVoltageProtectionEnabled,
    bool OverCurrentProtectionEnabled,
    bool LowRange,
    bool BuzzerEnabled,
    int PowerOnOutputMode)
{
    public static DcPowerSupplyOperatingMode Decode(ushort raw) => new(
        (raw & 0x0001) != 0,
        (raw & 0x0004) != 0,
        (raw & 0x0400) != 0,
        (raw & 0x0800) != 0,
        (raw >> 12) & 0x3);

    public ushort ToRaw()
    {
        int raw = 0;
        if (OverVoltageProtectionEnabled) raw |= 0x0001;
        if (OverCurrentProtectionEnabled) raw |= 0x0004;
        if (LowRange) raw |= 0x0400;
        if (BuzzerEnabled) raw |= 0x0800;
        raw |= (PowerOnOutputMode & 0x3) << 12;
        return (ushort)raw;
    }
}

/// <summary>
/// 设定值汇总：SCPI 用 VOLT?/CURR?/VOLT:PROT?/CURR:PROT?/OUTP? 读取；
/// RTU 用 2001/2002/2003/2005 设定寄存器 + 1007 状态位 0 读取。
/// </summary>
public sealed record DcPowerSupplySetpoints(
    double ReferenceVoltage,
    double ReferenceCurrent,
    double OverVoltage,
    double OverCurrent,
    bool OutputOn);

/// <summary>掉电保存的电压/电流基准（寄存器 2021 / 2022）。</summary>
public sealed record DcPowerSupplySavedReferences(double Voltage, double Current);

/// <summary>寄存器 2007 波特率代码 0~4 对应的实际波特率。</summary>
public static class DcPowerSupplyBaudRates
{
    private static readonly int[] Values = { 9600, 19200, 38400, 57600, 115200 };

    public static bool TryGetBaudRate(int code, out int baudRate)
    {
        if (code >= 0 && code < Values.Length)
        {
            baudRate = Values[code];
            return true;
        }
        baudRate = 0;
        return false;
    }

    public static bool TryGetCode(int baudRate, out int code)
    {
        for (int i = 0; i < Values.Length; i++)
        {
            if (Values[i] == baudRate)
            {
                code = i;
                return true;
            }
        }
        code = 0;
        return false;
    }
}
