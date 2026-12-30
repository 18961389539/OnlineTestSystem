using System.Globalization;
using System.Text.RegularExpressions;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>历史字符串效率值的分类：用于迁移审计，区分可安全回填与需人工核查的数据。</summary>
public enum EfficiencyTextKind
{
    Empty,
    /// <summary>区域无关的标准小数（例如 25.36）。</summary>
    InvariantDecimal,
    /// <summary>德语小数逗号（例如 25,36），可判定但需列入审计清单。</summary>
    CommaDecimal,
    /// <summary>歧义（例如 1,234 既可能是分组符也可能是小数）、超范围或不可解析。</summary>
    Ambiguous
}

/// <summary>
/// 效率百分比的统一数值入口。
/// 计算、判定、存储、JSON 与报表全部使用数值；只有界面显示时才格式化。
/// 解析失败一律返回 null（数据无效），绝不静默转成 0。
/// </summary>
public static class EfficiencyValue
{
    private static readonly Regex InvariantPattern = new(
        @"^[+-]?\d+(?:\.\d+)?$", RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex CommaDecimalPattern = new(
        @"^[+-]?\d+,\d{1,2}$", RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    /// <summary>效率百分比的合理范围；超出范围的字符串视为歧义/异常数据。</summary>
    public const double MinValidPct = 0.0;
    public const double MaxValidPct = 100.0;

    /// <summary>严格解析历史效率字符串；与系统区域无关，失败返回 null。</summary>
    public static double? TryParse(string? text)
        => TryParseWithKind(text, out _);

    /// <summary>解析并返回历史数据分类，供迁移审计使用。</summary>
    public static double? TryParseWithKind(string? text, out EfficiencyTextKind kind)
    {
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            kind = EfficiencyTextKind.Empty;
            return null;
        }

        if (InvariantPattern.IsMatch(value))
        {
            if (double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out double parsed)
                && double.IsFinite(parsed)
                && parsed >= MinValidPct && parsed <= MaxValidPct)
            {
                kind = EfficiencyTextKind.InvariantDecimal;
                return parsed;
            }
            kind = EfficiencyTextKind.Ambiguous;
            return null;
        }

        // 德语/法语小数逗号：仅接受 1~2 位小数，避免把千分位分组（1,234）误认成小数。
        if (CommaDecimalPattern.IsMatch(value))
        {
            string normalized = value.Replace(',', '.');
            if (double.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out double parsed)
                && double.IsFinite(parsed)
                && parsed >= MinValidPct && parsed <= MaxValidPct)
            {
                kind = EfficiencyTextKind.CommaDecimal;
                return parsed;
            }
        }

        kind = EfficiencyTextKind.Ambiguous;
        return null;
    }

    /// <summary>
    /// 取记录中的效率数值：优先数值列；老记录数值列为空时严格兼容解析字符串列。
    /// 无效返回 null，调用方必须按「数据无效」处理，不得回退 0。
    /// </summary>
    public static double? Of(TestRecord? record)
    {
        if (record == null) return null;
        if (record.ExportEfficiencyPct.HasValue)
            return double.IsFinite(record.ExportEfficiencyPct.Value)
                ? record.ExportEfficiencyPct.Value
                : null;
        return TryParse(record.ExportEta);
    }

    /// <summary>以区域无关格式写入兼容字符串列（历史读取方仍可读）。</summary>
    public static string ToInvariantText(double value)
        => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
