using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Probes;

namespace OnlineTestSystem.Hardware.Serial;

/// <summary>
/// 多机共用一条串口总线的判定（典型场景：4I4D 与 ZWD415 同接一条 RS485 总线）。
/// 只有同为 Modbus RTU 从站、串口线路参数一致、从站地址互不相同才允许共用；
/// 218A（SCPI 文本）、PA63000（自定义帧）与 SCPI 模式的直流电源不支持共用。
/// </summary>
public static class SerialPortSharing
{
    public static bool IsMultiDropCapable(DeviceKind kind, SerialConnectionParams parameters) => kind switch
    {
        DeviceKind.Io or DeviceKind.Electric or DeviceKind.TempHumi => true,
        DeviceKind.PowerSupply => parameters.Protocol == PowerSupplyProtocol.ModbusRtu,
        _ => false
    };

    public static bool CanShare(
        DeviceKind firstKind,
        SerialConnectionParams first,
        DeviceKind secondKind,
        SerialConnectionParams second)
    {
        if (firstKind == secondKind) return false;
        if (!string.Equals(first.PortName?.Trim(), second.PortName?.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (!IsMultiDropCapable(firstKind, first) || !IsMultiDropCapable(secondKind, second))
            return false;
        if (first.BaudRate != second.BaudRate
            || first.Parity != second.Parity
            || first.DataBits != second.DataBits
            || first.StopBits != second.StopBits)
            return false;
        return first.SlaveAddress != second.SlaveAddress;
    }
}
