using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 直流供电 / 交流供电两路输出的软件互锁控制。
/// 选择某一路时按「先断另一路、再通目标路」执行，并回读确认两路不会同时闭合；
/// 测试结束、中止或停止输出时两路同时断开。
/// </summary>
public static class IoSupplyControl
{
    /// <summary>
    /// 选择供电类型并确认互锁。任一命令失败或回读不满足「目标路通、另一路断」时返回 false。
    /// </summary>
    public static async Task<bool> SelectAsync(
        IIOController io, IoChannelMapping map, PowerSupplyType type, CancellationToken ct = default)
    {
        int target = map.SupplyChannel(type);
        int other = map.OppositeSupplyChannel(type);

        // 互锁：先断另一路，再通目标路（先断后合，杜绝两路同时闭合）
        if (!await io.SetChannelAsync(other, false, ct)) return false;
        if (!await io.SetChannelAsync(target, true, ct)) return false;

        var outputs = await io.ReadOutputsAsync(ct);
        return outputs != null && IsOn(outputs, target) && !IsOn(outputs, other);
    }

    /// <summary>同时断开直流供电与交流供电两路输出。</summary>
    public static async Task<bool> TurnOffBothAsync(
        IIOController io, IoChannelMapping map, CancellationToken ct = default)
    {
        bool dcOff = await io.SetChannelAsync(map.DcPower, false, ct);
        bool acOff = await io.SetChannelAsync(map.AcPower, false, ct);
        return dcOff && acOff;
    }

    /// <summary>输出状态数组中指定通道是否接通（通道号 1..8）。</summary>
    public static bool IsOn(bool[] states, int channel)
        => channel >= 1 && channel <= states.Length && states[channel - 1];
}
