using System.Text.Json;

namespace OnlineTestSystem.Core.Models;

/// <summary>
/// IO 卡通道映射：功能 → 通道号（1..8）。默认按现场 8 进 8 出接线：
/// 输出 Y1 直流供电、Y2 交流供电、Y3 全开气缸、Y4 效率气缸、Y5 黄灯、Y6 绿灯、Y7 红灯、Y8 蜂鸣器；
/// 输入 X1 急停、X2 左手启动、X3 右手启动。
/// 以 JSON 存在 runtime_settings.IoChannelMapJson，可在系统设置页修改。
/// </summary>
public sealed class IoChannelMapping
{
    public const int OutputChannelCount = 8;
    public const int InputChannelCount = 8;

    // 输出功能 → 通道号（1..8，对应 Y1..Y8）
    public int DcPower { get; set; } = 1;
    public int AcPower { get; set; } = 2;
    public int OpenCylinder { get; set; } = 3;
    public int EtaCylinder { get; set; } = 4;
    public int YellowLight { get; set; } = 5;
    public int GreenLight { get; set; } = 6;
    public int RedLight { get; set; } = 7;
    public int Buzzer { get; set; } = 8;

    // 输入功能 → 通道号（1..8，对应 X1..X8）
    public int EmergencyStop { get; set; } = 1;
    public int LeftStart { get; set; } = 2;
    public int RightStart { get; set; } = 3;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static IoChannelMapping Default => new();

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// 解析配置 JSON；空串、格式错误、越界或重复通道一律回退默认映射，
    /// 避免一份坏配置把继电器/灯引到错误通道。
    /// </summary>
    public static IoChannelMapping FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try
        {
            var map = JsonSerializer.Deserialize<IoChannelMapping>(json, JsonOptions);
            return map != null && map.IsValid() ? map : Default;
        }
        catch (JsonException)
        {
            return Default;
        }
    }

    public static bool IsOutputChannel(int channel) => channel is >= 1 and <= OutputChannelCount;
    public static bool IsInputChannel(int channel) => channel is >= 1 and <= InputChannelCount;

    /// <summary>供电类型对应的输出通道号（交流 → AcPower，直流 → DcPower）。</summary>
    public int SupplyChannel(PowerSupplyType type) => type == PowerSupplyType.Dc ? DcPower : AcPower;

    /// <summary>与给定供电类型互锁的另一路输出通道号。</summary>
    public int OppositeSupplyChannel(PowerSupplyType type) => type == PowerSupplyType.Dc ? AcPower : DcPower;

    /// <summary>该输出通道是否为供电通道（直流供电或交流供电）。</summary>
    public bool IsSupplyChannel(int channel) => channel == DcPower || channel == AcPower;

    /// <summary>所有输出通道在 1..8 内且互不重复；输入通道同理。</summary>
    public bool IsValid()
        => OutputChannels().All(IsOutputChannel)
           && OutputChannels().Distinct().Count() == OutputChannels().Length
           && InputChannels().All(IsInputChannel)
           && InputChannels().Distinct().Count() == InputChannels().Length;

    /// <summary>输出功能是否存在重复分配；有则返回冲突的 Y 通道号。</summary>
    public bool TryFindOutputConflict(out int channel) => TryFindConflict(OutputChannels(), out channel);

    /// <summary>输入功能是否存在重复分配；有则返回冲突的 X 通道号。</summary>
    public bool TryFindInputConflict(out int channel) => TryFindConflict(InputChannels(), out channel);

    private int[] OutputChannels() => new[]
    {
        DcPower, AcPower, OpenCylinder, EtaCylinder, YellowLight, GreenLight, RedLight, Buzzer
    };

    private int[] InputChannels() => new[] { EmergencyStop, LeftStart, RightStart };

    private static bool TryFindConflict(int[] channels, out int channel)
    {
        channel = 0;
        var seen = new HashSet<int>();
        foreach (int c in channels)
        {
            if (!seen.Add(c))
            {
                channel = c;
                return true;
            }
        }
        return false;
    }
}
