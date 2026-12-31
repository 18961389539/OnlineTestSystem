namespace OnlineTestSystem.Core.Models;

/// <summary>PA63000 变频电源可读测量量操作码（0x60~0x67）。</summary>
public enum Pa63000MeasurementKind
{
    /// <summary>0x60：电流有效值（0.001 A）。</summary>
    Irms = 0x60,
    /// <summary>0x61：电压有效值（0.1 V）。</summary>
    Vrms = 0x61,
    /// <summary>0x62：电流峰值（0.001 A）。</summary>
    Ipeak = 0x62,
    /// <summary>0x63：电压峰值（0.1 V）。</summary>
    Vpeak = 0x63,
    /// <summary>0x64：视在功率（0.1 VA）。</summary>
    Pva = 0x64,
    /// <summary>0x65：有功功率（0.1 W）。</summary>
    Pw = 0x65,
    /// <summary>0x66：功率因数（0.001）。</summary>
    Pf = 0x66,
    /// <summary>0x67：频率（0.1 Hz）。</summary>
    Freq = 0x67
}

/// <summary>0x30 输出状态数据解码：字节 0 电流过载、字节 1 电源故障、字节 2 高低档、字节 3 是否输出。</summary>
public sealed record Pa63000OutputStatus(
    uint Raw,
    bool IsOutputOn,
    bool IsCurrentOverload,
    bool IsPowerFault,
    bool IsHighRange)
{
    public static Pa63000OutputStatus Decode(uint raw) => new(
        raw,
        IsCurrentOverload: (raw & 0xFF) != 0,
        IsPowerFault: ((raw >> 8) & 0xFF) != 0,
        IsHighRange: ((raw >> 16) & 0xFF) != 0,
        IsOutputOn: ((raw >> 24) & 0xFF) != 0);
}
