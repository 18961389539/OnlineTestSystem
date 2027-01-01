using System.Globalization;
using System.Text.Json;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 旧版 AirPerformanceTestSystem 的标定默认口径：
/// <list type="bullet">
/// <item>只有按孔径的真空度修正系数（旧 <c>holes.cfg</c> 的 HKA/HKB）；</item>
/// <item>没有 KOpenQ/KOpenPow/KOpenCur/KP2/KEta/KShutH/KRpm 这些标量修正（等价于全部 1.0）；</item>
/// <item>旧 A 箱孔径单位为英寸，新系统统一按 mm 存储/匹配，导入时乘以 25.4 换算。</item>
/// </list>
/// </summary>
public static class LegacyCalibrationDefaults
{
    public const double MmPerInch = 25.4;

    /// <summary>旧 holes.cfg 的 B 箱（IEC）孔径(mm)→真空度系数，按孔径升序。</summary>
    public static readonly IReadOnlyList<CalibrationHoleFactor> BoxBHoleFactors = new[]
    {
        new CalibrationHoleFactor(0, 1.0),
        new CalibrationHoleFactor(6.5, 0.993),
        new CalibrationHoleFactor(10, 1.016),
        new CalibrationHoleFactor(13, 1.027),
        new CalibrationHoleFactor(16, 1.062),
        new CalibrationHoleFactor(19, 1.109),
        new CalibrationHoleFactor(23, 1.182),
        new CalibrationHoleFactor(30, 1.291),
        new CalibrationHoleFactor(40, 1.128),
        new CalibrationHoleFactor(50, 1.37)
    };

    /// <summary>旧 holes.cfg 的 A 箱（ASTM）孔径由英寸换算为 mm，旧系数全部为 1.0。</summary>
    public static readonly IReadOnlyList<CalibrationHoleFactor> BoxAHoleFactors = new[]
    {
        new CalibrationHoleFactor(0, 1.0),
        new CalibrationHoleFactor(2.5 * MmPerInch, 1.0),
        new CalibrationHoleFactor(2.25 * MmPerInch, 1.0),
        new CalibrationHoleFactor(2.0 * MmPerInch, 1.0),
        new CalibrationHoleFactor(1.75 * MmPerInch, 1.0),
        new CalibrationHoleFactor(1.5 * MmPerInch, 1.0),
        new CalibrationHoleFactor(1.375 * MmPerInch, 1.0),
        new CalibrationHoleFactor(1.25 * MmPerInch, 1.0),
        new CalibrationHoleFactor(1.125 * MmPerInch, 1.0),
        new CalibrationHoleFactor(1.0 * MmPerInch, 1.0),
        new CalibrationHoleFactor(0.875 * MmPerInch, 1.0),
        new CalibrationHoleFactor(0.75 * MmPerInch, 1.0),
        new CalibrationHoleFactor(0.625 * MmPerInch, 1.0),
        new CalibrationHoleFactor(0.5 * MmPerInch, 1.0),
        new CalibrationHoleFactor(0.375 * MmPerInch, 1.0),
        new CalibrationHoleFactor(0.25 * MmPerInch, 1.0)
    }
    .OrderBy(x => x.HoleSizeMm)
    .ToArray();

    public static IReadOnlyList<CalibrationHoleFactor> FactorsFor(TestBox box, LegacyHolesConfig? legacy)
        => legacy?.FactorsFor(box)
           ?? (box == TestBox.A ? BoxAHoleFactors : BoxBHoleFactors);

    public static string HoleFactorsJsonFor(TestBox box, LegacyHolesConfig? legacy)
        => CalibrationHoleFactors.Serialize(FactorsFor(box, legacy));

    public static string HoleFactorsJsonFor(string profileKey, LegacyHolesConfig? legacy)
    {
        TestBox box = TestBoxes.FromProfileKey(profileKey) ?? TestBox.B;
        return HoleFactorsJsonFor(box, legacy);
    }

    /// <summary>按旧程序口径创建默认标定档：标量系数全部 1，仅带旧孔径系数表。</summary>
    public static CalibrationProfile CreateProfile(TestBox box, LegacyHolesConfig? legacy = null)
        => new()
        {
            ProfileKey = TestBoxes.ProfileKey(box),
            // 标定参考电压与标准试验电压同源：B 箱（CN/EU）220V，A 箱（US/ASTM）120V。
            StandardVoltage = box == TestBox.A ? 120 : 220,
            HoleFactorsJson = HoleFactorsJsonFor(box, legacy)
        };
}

/// <summary>
/// 旧版 <c>holes.cfg</c>（HolesA/HKA/HolesB/HKB）解析。
/// 旧格式两段 CSV 首位均为占位项，解析时丢弃首项后按位置配对；
/// A 箱孔径按旧程序惯例为英寸，转换为 mm；B 箱孔径本身为 mm。
/// </summary>
public sealed class LegacyHolesConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private LegacyHolesConfig(
        IReadOnlyList<CalibrationHoleFactor> boxA,
        IReadOnlyList<CalibrationHoleFactor> boxB)
    {
        BoxA = boxA;
        BoxB = boxB;
    }

    public IReadOnlyList<CalibrationHoleFactor> BoxA { get; }
    public IReadOnlyList<CalibrationHoleFactor> BoxB { get; }

    public IReadOnlyList<CalibrationHoleFactor> FactorsFor(TestBox box)
        => box == TestBox.A ? BoxA : BoxB;

    public static bool TryLoad(string? path, out LegacyHolesConfig? config, out string? error)
    {
        config = null;
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Path is empty.";
            return false;
        }

        try
        {
            if (!File.Exists(path))
            {
                error = "File not found.";
                return false;
            }
            return TryParse(File.ReadAllText(path), out config, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryParse(string? json, out LegacyHolesConfig? config, out string? error)
    {
        config = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "holes.cfg is empty.";
            return false;
        }

        LegacyHolesDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<LegacyHolesDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON: {ex.Message}";
            return false;
        }

        if (dto == null)
        {
            error = "holes.cfg content is null.";
            return false;
        }

        if (!TryParseTable(dto.HolesB, dto.HKB, holesAreInches: false, out var boxB, out error)
            || !TryParseTable(dto.HolesA, dto.HKA, holesAreInches: true, out var boxA, out error))
        {
            return false;
        }

        config = new LegacyHolesConfig(boxA, boxB);
        return true;
    }

    private static bool TryParseTable(
        string? holesCsv,
        string? factorsCsv,
        bool holesAreInches,
        out IReadOnlyList<CalibrationHoleFactor> factors,
        out string? error)
    {
        factors = Array.Empty<CalibrationHoleFactor>();
        error = null;

        string[] holes = (holesCsv ?? string.Empty).Split(',');
        string[] rawFactors = (factorsCsv ?? string.Empty).Split(',');
        if (holes.Length < 2 || rawFactors.Length != holes.Length)
        {
            error = "Hole and factor count mismatch (first item is a placeholder in legacy holes.cfg).";
            return false;
        }

        var entries = new List<CalibrationHoleFactor>(holes.Length - 1);
        for (int i = 1; i < holes.Length; i++)
        {
            if (!double.TryParse(holes[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double hole)
                || !double.IsFinite(hole) || hole < 0)
            {
                error = $"Invalid hole size at index {i}: '{holes[i]}'.";
                return false;
            }
            if (!double.TryParse(rawFactors[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double factor)
                || !double.IsFinite(factor) || factor <= 0)
            {
                error = $"Invalid hole factor at index {i}: '{rawFactors[i]}'.";
                return false;
            }

            double holeMm = holesAreInches ? Math.Round(hole * LegacyCalibrationDefaults.MmPerInch, 6) : hole;
            entries.Add(new CalibrationHoleFactor(holeMm, factor));
        }

        string canonical = CalibrationHoleFactors.Serialize(entries);
        if (!CalibrationHoleFactors.TryParse(canonical, out factors, out string? parseError))
        {
            error = parseError ?? "Hole factor table is invalid.";
            return false;
        }
        return true;
    }

    private sealed class LegacyHolesDto
    {
        public string? HolesB { get; set; }
        public string? HKB { get; set; }
        public string? HolesA { get; set; }
        public string? HKA { get; set; }
    }
}
