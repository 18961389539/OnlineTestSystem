using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Drivers;

// PA63000 变频电源完整通信库：补齐设定值回读、输出状态解码与单项测量读取。
// 操作码全部来自既有协议常量（0x30 输出状态、0x31 目标频率、0x32 高档电压、0x33 自动档电压、
// 0x34 最大电流、0x4A 序列号、0x60~0x67 测量量）；读写复用主文件的帧构造与帧校验。
public sealed partial class Pa63000AcPowerSource
{
    /// <summary>读 0x30 输出状态原始值。</summary>
    public async Task<uint?> ReadOutputStatusRawAsync(CancellationToken ct = default)
        => IsConnected ? await ReadValueAsync(OpOutputStatus, ct).ConfigureAwait(false) : null;

    /// <summary>读 0x30 输出状态并解码。</summary>
    public async Task<Pa63000OutputStatus?> ReadOutputStatusAsync(CancellationToken ct = default)
        => await ReadOutputStatusRawAsync(ct).ConfigureAwait(false) is { } raw
            ? Pa63000OutputStatus.Decode(raw)
            : null;

    /// <summary>读 0x31 目标频率（Hz，原始值 /10）。</summary>
    public async Task<double?> ReadTargetFrequencyAsync(CancellationToken ct = default)
        => await ReadValueAsync(OpTargetFrequency, ct).ConfigureAwait(false) is { } raw
            ? Math.Round(raw / 10.0, 1)
            : null;

    /// <summary>读 0x32 高档目标电压（V，原始值 /10）。</summary>
    public async Task<double?> ReadHighRangeVoltageAsync(CancellationToken ct = default)
        => await ReadValueAsync(OpHighRangeVoltage, ct).ConfigureAwait(false) is { } raw
            ? Math.Round(raw / 10.0, 1)
            : null;

    /// <summary>读 0x33 自动档目标电压（V，原始值 /10）。</summary>
    public async Task<double?> ReadAutoRangeVoltageAsync(CancellationToken ct = default)
        => await ReadValueAsync(OpAutoRangeVoltage, ct).ConfigureAwait(false) is { } raw
            ? Math.Round(raw / 10.0, 1)
            : null;

    /// <summary>读 0x34 最大电流阈值（A，原始值 /1000）。</summary>
    public async Task<double?> ReadMaxCurrentAsync(CancellationToken ct = default)
        => await ReadValueAsync(OpMaxCurrent, ct).ConfigureAwait(false) is { } raw
            ? Math.Round(raw / 1000.0, 3)
            : null;

    /// <summary>读单项测量量的原始 4 字节值（0x60~0x67）。</summary>
    public async Task<uint?> ReadMeasurementRawAsync(Pa63000MeasurementKind kind, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(kind)) return null;
        return await ReadValueAsync((byte)kind, ct).ConfigureAwait(false);
    }

    /// <summary>读单项测量量并换算为手册单位。</summary>
    public async Task<double?> ReadMeasurementAsync(Pa63000MeasurementKind kind, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(kind)) return null;
        uint? raw = await ReadValueAsync((byte)kind, ct).ConfigureAwait(false);
        if (raw == null) return null;
        return ScaleMeasurement(kind, raw.Value);
    }

    /// <summary>按手册换算规则把 0x60~0x67 原始值转为物理量。</summary>
    public static bool TryScaleMeasurement(Pa63000MeasurementKind kind, uint raw, out double value)
    {
        value = 0;
        switch (kind)
        {
            case Pa63000MeasurementKind.Irms:
                value = Math.Round(raw / 1000.0, 3);
                return true;
            case Pa63000MeasurementKind.Vrms:
                value = Math.Round(raw / 10.0, 1);
                return true;
            case Pa63000MeasurementKind.Ipeak:
                value = Math.Round(raw / 1000.0, 3);
                return true;
            case Pa63000MeasurementKind.Vpeak:
                value = Math.Round(raw / 10.0, 1);
                return true;
            case Pa63000MeasurementKind.Pva:
                value = Math.Round(raw / 10.0, 1);
                return true;
            case Pa63000MeasurementKind.Pw:
                value = Math.Round(raw / 10.0, 1);
                return true;
            case Pa63000MeasurementKind.Pf:
                value = Math.Round(raw / 1000.0, 3);
                return true;
            case Pa63000MeasurementKind.Freq:
                value = Math.Round(raw / 10.0, 1);
                return true;
            default:
                return false;
        }
    }

    private static double ScaleMeasurement(Pa63000MeasurementKind kind, uint raw)
        => TryScaleMeasurement(kind, raw, out double value) ? value : 0;
}
