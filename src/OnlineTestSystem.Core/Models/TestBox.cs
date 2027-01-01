namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 测试箱型（旧版 AirPerformanceTestSystem 口径）：
/// B = IEC62885-2（欧标/B 箱），A = ASTM F558（美标/A 箱）。
/// </summary>
public enum TestBox
{
    B = 0,
    A = 1
}

/// <summary>
/// 箱型与标定档键、配方历史字段之间的统一映射。
/// 旧配方里的 <see cref="VacuumModelSetting.CalibrationProfileKey"/> 曾用于 Amend3a/Amend3b/Default，
/// 现在按旧程序口径改存箱型标定档键（BoxB / BoxA），历史值按 B/A 语义兼容解析。
/// </summary>
public static class TestBoxes
{
    public const string BoxBProfileKey = "BoxB";
    public const string BoxAProfileKey = "BoxA";

    public static IReadOnlyList<TestBox> All { get; } = new[] { TestBox.B, TestBox.A };

    /// <summary>箱型对应的标定档键（标定表里的 ProfileKey）。</summary>
    public static string ProfileKey(TestBox box)
        => box == TestBox.A ? BoxAProfileKey : BoxBProfileKey;

    /// <summary>箱型短码（写入快照/报告，稳定英文标识）。</summary>
    public static string Code(TestBox box) => box == TestBox.A ? "A" : "B";

    /// <summary>解析 "A"/"B" 短码；未知值返回 fallback。</summary>
    public static TestBox ParseCode(string? code, TestBox fallback = TestBox.B)
        => code?.Trim().ToUpperInvariant() switch
        {
            "A" => TestBox.A,
            "B" => TestBox.B,
            _ => fallback
        };

    /// <summary>完整标定档键（BoxA/BoxB）转箱型；不是箱型键返回 null。</summary>
    public static TestBox? FromProfileKey(string? profileKey)
        => profileKey?.Trim().ToUpperInvariant() switch
        {
            "BOXA" => TestBox.A,
            "BOXB" => TestBox.B,
            _ => null
        };

    /// <summary>配方按标准给出的默认箱型：美标 ASTM 用 A 箱，其余（国标/欧标/IEC）用 B 箱。</summary>
    public static TestBox FromStandard(TestStandard standard)
        => standard == TestStandard.US ? TestBox.A : TestBox.B;

    /// <summary>
    /// 解析配方选择的箱型：
    /// 1) CalibrationProfileKey 为 BoxA/BoxB → 直接取；
    /// 2) 历史 Amend3a/Amend3b/Default → Amend3a/Default 归 B 箱、Amend3b 归 A 箱；
    /// 3) 空或未知 → 按配方适用标准回退（US → A 箱，其余 → B 箱）。
    /// </summary>
    public static TestBox ResolveBox(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);
        TestBox? explicitBox = FromProfileKey(model.CalibrationProfileKey);
        if (explicitBox.HasValue) return explicitBox.Value;

        switch (model.CalibrationProfileKey?.Trim().ToUpperInvariant())
        {
            case "AMEND3A":
            case "DEFAULT":
                return TestBox.B;
            case "AMEND3B":
                return TestBox.A;
            default:
                return FromStandard(model.Standard);
        }
    }

    /// <summary>把历史/空标定档键规范为箱型键；无法识别返回 null（配置校验用）。</summary>
    public static string? NormalizeProfileKey(string? profileKey)
    {
        string? trimmed = profileKey?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        return trimmed.ToUpperInvariant() switch
        {
            "BOXA" => BoxAProfileKey,
            "BOXB" => BoxBProfileKey,
            "AMEND3A" or "DEFAULT" => BoxBProfileKey,
            "AMEND3B" => BoxAProfileKey,
            _ => null
        };
    }
}
