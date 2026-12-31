using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Drivers;

namespace OnlineTestSystem.Hardware.Probes;

/// <summary>
/// 一台设备实际使用的串口连接参数。既是自动探测的命中结果，
/// 也是运行期覆盖驱动波特率/停止位的载体（无需新增数据库列或 EF 迁移）。
/// </summary>
public sealed record SerialConnectionParams(
    string PortName,
    int BaudRate,
    Parity Parity = System.IO.Ports.Parity.None,
    int DataBits = 8,
    StopBits StopBits = System.IO.Ports.StopBits.One,
    byte SlaveAddress = 0x01,
    PowerSupplyProtocol Protocol = PowerSupplyProtocol.ModbusRtu)
{
    /// <summary>
    /// 按设备既有协议默认值构造参数（218A 为两停止位；ZWD415 默认从站 2；
    /// IO 模块按手册默认 38400，S/X 外壳型号为 9600，由自动探测覆盖）。
    /// </summary>
    public static SerialConnectionParams FromSettings(
        DeviceKind kind,
        string portName,
        PowerSupplyProtocol protocol = PowerSupplyProtocol.ModbusRtu) => kind switch
    {
        DeviceKind.Pressure => new(portName, 9600, StopBits: System.IO.Ports.StopBits.Two),
        DeviceKind.Electric => new(portName, 9600, SlaveAddress: Zwd415ElectricMeter.DefaultSlaveAddress),
        DeviceKind.PowerSupply => new(portName, 9600, Protocol: protocol),
        DeviceKind.Io => new(portName, 38400),
        _ => new(portName, 9600)
    };

    public string Describe() => $"{PortName} @ {BaudRate},{Parity},{DataBits},{StopBits}";
}

/// <summary>自动探测命中结果：设备类型、完整连接参数、原始应答与一句话摘要。</summary>
public sealed record SerialProbeResult(
    DeviceKind Device,
    SerialConnectionParams Parameters,
    string ResponseHex,
    string Summary)
{
    public string Describe() =>
        $"{Device}: {Parameters.Describe()} (slave=0x{Parameters.SlaveAddress:X2}) — {Summary}";
}
