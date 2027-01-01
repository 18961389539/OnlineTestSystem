using System.Globalization;
using System.Text.Json;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 按孔板直径(mm)配置的真空度修正系数（旧程序 HoleHK 的等价物）。
/// 测试时按当前步骤的孔板直径取对应系数；未配置的孔径按 1.0 处理，
/// 孔径 0（全闭）未配置时沿用原 <see cref="CalibrationProfile.KShutH"/>。
/// </summary>
public sealed record CalibrationHoleFactor(double HoleSizeMm, double Factor);

/// <summary>
/// 标定档里“孔径 → 真空度系数”表的解析、校验、序列化与取用。
/// 表以 JSON 数组存在 <see cref="CalibrationProfile.HoleFactorsJson"/>：
/// <c>[{"HoleSizeMm":50,"Factor":1.37}, ...]</c>。
/// </summary>
public static class CalibrationHoleFactors
{
    /// <summary>孔径匹配容差：界面录入与配方孔径都保留有限小数，避免浮点表示差一丁点就匹配不上。</summary>
    public const double HoleToleranceMm = 1e-6;

    /// <summary>全闭孔（无孔板）的孔径约定。</summary>
    public const double ClosedHoleSizeMm = 0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 解析并校验 JSON。空串/null 视为“未配置”，返回空表；格式错误、数值非法、孔径重复返回 false。
    /// </summary>
    public static bool TryParse(
        string? json,
        out IReadOnlyList<CalibrationHoleFactor> factors,
        out string? error)
    {
        factors = Array.Empty<CalibrationHoleFactor>();
        error = null;

        if (string.IsNullOrWhiteSpace(json))
            return true;

        List<CalibrationHoleFactor?>? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<List<CalibrationHoleFactor?>>(json, JsonOptions);
        }
        catch (JsonException)
        {
            error = "Invalid JSON.";
            return false;
        }

        if (parsed == null)
        {
            error = "Hole factor list is null.";
            return false;
        }

        var list = new List<CalibrationHoleFactor>(parsed.Count);
        foreach (CalibrationHoleFactor? item in parsed)
        {
            if (item == null)
            {
                error = "Hole factor entry is null.";
                return false;
            }
            if (!double.IsFinite(item.HoleSizeMm) || item.HoleSizeMm < 0)
            {
                error = "Hole size must be a finite number greater than or equal to 0.";
                return false;
            }
            if (!double.IsFinite(item.Factor) || item.Factor <= 0)
            {
                error = "Hole factor must be a finite number greater than 0.";
                return false;
            }
            list.Add(new CalibrationHoleFactor(Math.Round(item.HoleSizeMm, 6), item.Factor));
        }

        var sorted = list.OrderBy(x => x.HoleSizeMm).ToList();
        for (int i = 1; i < sorted.Count; i++)
        {
            if (Math.Abs(sorted[i].HoleSizeMm - sorted[i - 1].HoleSizeMm) <= HoleToleranceMm)
            {
                error = "Duplicate hole size.";
                return false;
            }
        }

        factors = sorted;
        return true;
    }

    /// <summary>解析但不抛异常；非法 JSON/重复孔径时返回空表（运行时校验应已拦住非法配置）。</summary>
    public static IReadOnlyList<CalibrationHoleFactor> ParseOrEmpty(string? json)
        => TryParse(json, out var factors, out _) ? factors : Array.Empty<CalibrationHoleFactor>();

    /// <summary>校验 JSON 是否合法（空串合法）。</summary>
    public static bool IsValidJson(string? json) => TryParse(json, out _, out _);

    /// <summary>
    /// 规范序列化：按孔径升序、固定属性名，空表写成空串，保证版本指纹不受录入顺序影响。
    /// 调用方应先保证数值合法（界面输入规则与保存前校验负责）。
    /// </summary>
    public static string Serialize(IEnumerable<CalibrationHoleFactor> factors)
    {
        ArgumentNullException.ThrowIfNull(factors);
        var list = factors
            .Select(x => new CalibrationHoleFactor(Math.Round(x.HoleSizeMm, 6), x.Factor))
            .OrderBy(x => x.HoleSizeMm)
            .ToList();
        return list.Count == 0 ? string.Empty : JsonSerializer.Serialize(list);
    }

    /// <summary>
    /// 取某孔径对应的真空度系数：
    /// 1) 表中有同孔径条目 → 用它；
    /// 2) 没有且是全闭孔（0）→ 沿用 <see cref="CalibrationProfile.KShutH"/>（兼容旧标定数据）；
    /// 3) 其他孔径未配置 → 1.0（不修正）。
    /// </summary>
    public static double Resolve(CalibrationProfile profile, double holeSizeMm)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (TryParse(profile.HoleFactorsJson, out var factors, out _))
        {
            foreach (var entry in factors)
            {
                if (Math.Abs(entry.HoleSizeMm - holeSizeMm) <= HoleToleranceMm)
                    return entry.Factor;
            }
        }

        return holeSizeMm <= 0.1 ? profile.KShutH : 1.0;
    }

    /// <summary>将表序列化成适合审计/日志显示的稳定文本（仅测试/错误提示用）。</summary>
    public static string Describe(IEnumerable<CalibrationHoleFactor> factors)
        => string.Join(", ", factors
            .OrderBy(x => x.HoleSizeMm)
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"{x.HoleSizeMm:0.###}mm={x.Factor:R}")));
}
