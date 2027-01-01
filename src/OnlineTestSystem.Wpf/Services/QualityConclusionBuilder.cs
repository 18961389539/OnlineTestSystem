using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>结论卡的语义色档：决定卡片配什么底色，与"红=NG"的其它区域保持一致。</summary>
public enum QualityConclusionTone
{
    /// <summary>区间内没有记录：不是好也不是坏，只是没得看。</summary>
    NoData,

    /// <summary>无不良。</summary>
    Good,

    /// <summary>有不良，但良率仍达目标。</summary>
    Watch,

    /// <summary>良率低于目标。</summary>
    Bad
}

/// <summary>一句话结论：标题 + 建议动作 + 是否可钻到 NG 明细。</summary>
public sealed record QualityConclusion(
    QualityConclusionTone Tone,
    string Headline,
    string Detail,
    string? TopNgKey,
    bool HasNgFocus)
{
    public static QualityConclusion Empty { get; } = new(
        QualityConclusionTone.NoData, string.Empty, string.Empty, null, false);
}

/// <summary>
/// 把质量统计结果翻译成一句人能直接读的结论。
/// <para>
/// 只吃 <see cref="QualitySummary"/>（同步、每次刷新都有），不吃 <c>QualityInsightSummary</c>
/// （异步加载、可能还没到）——否则结论卡会先空白再跳字，比不显示更晃眼。
/// </para>
/// <para>
/// 规则表驱动，不引入模型生成：现场要的是"同样的数据永远给同样的建议"，
/// 这样质检之间才能对同一张表得出同一个处置动作。
/// </para>
/// </summary>
public static class QualityConclusionBuilder
{
    public static QualityConclusion Build(
        QualitySummary? summary,
        Func<string, string> labelOf,
        double targetYield,
        double targetCpk = 1.33)
    {
        ArgumentNullException.ThrowIfNull(labelOf);

        if (summary is null || !summary.HasData)
        {
            return new QualityConclusion(
                QualityConclusionTone.NoData,
                Loc.F("QaConclusionNoData",
                    "No test records between {0} and {1}. Widen the date range or clear the model filter.",
                    summary?.From.ToString("d") ?? "-",
                    summary?.To.ToString("d") ?? "-"),
                string.Empty,
                null,
                false);
        }

        string delta = DescribeDelta(summary);

        // Top NG 取占比最高的一项。Pareto 已按次数降序，这里取第一个有效项即可。
        var top = summary.NgReasons
            .Where(x => x.Count > 0)
            .OrderByDescending(x => x.Count)
            .FirstOrDefault();

        if (top is null)
        {
            var tone = summary.Ng == 0 ? QualityConclusionTone.Good : QualityConclusionTone.Watch;
            return new QualityConclusion(
                tone,
                Loc.F("QaConclusionHeadlineOk",
                    "Yield {0}%{1}. No out-of-limit items in this range.",
                    FormatPercent(summary.YieldPercent), delta),
                summary.Ng == 0
                    ? Loc.T("QaConclusionHintKeep",
                        "Keep the current fixture and calibration; the next change should be justified by data.")
                    : Loc.T("QaConclusionHintNoReason",
                        "NG exists but no out-of-limit item could be identified. Check the spec snapshot and judgement switches."),
                null,
                false);
        }

        string label = labelOf(top.Key);
        var conclusionTone = summary.YieldPercent >= targetYield
            ? QualityConclusionTone.Watch
            : QualityConclusionTone.Bad;

        string headline = Loc.F("QaConclusionHeadlineWithNg",
            "Yield {0}%{1}. The main defect is {2} ({3}%).",
            FormatPercent(summary.YieldPercent), delta, label, FormatPercent(top.Percent));

        string detail = Loc.F("QaConclusionSuggest", "{0}", SuggestionFor(top.Key));

        // 过程能力不足与"当下这批不良"是两件事，但都指向同一个处置动作，所以并进同一句补充。
        // 口径与过程能力表一致：有效指数取 Cpk（缺失时回退 Ppk），低于目标 Cpk 即视为不足。
        double effectiveTargetCpk = double.IsFinite(targetCpk) ? Math.Clamp(targetCpk, 1.0, 3.0) : 1.33;
        int weakCapability = summary.Capability.Count(x => (x.Cpk ?? x.Ppk) is { } index && index < effectiveTargetCpk);
        if (weakCapability > 0)
        {
            string capabilityNote = Loc.F("QaConclusionCapability",
                "{0} item(s) also have insufficient capability (Cpk < {1:0.00}).",
                weakCapability, effectiveTargetCpk);
            detail = string.IsNullOrEmpty(detail) ? capabilityNote : detail + " " + capabilityNote;
        }

        // Unknown 是"NG 但定位不到超差项"，钻进去查不到东西，所以不给钻取按钮。
        bool drillable = !string.Equals(top.Key, QualityStatisticsKeys.UnknownReason, StringComparison.Ordinal);

        return new QualityConclusion(conclusionTone, headline, detail, top.Key, drillable);
    }

    /// <summary>环比短语自带分隔符，让中/英/德三语各自决定标点与语序。</summary>
    private static string DescribeDelta(QualitySummary summary)
    {
        var previous = summary.Comparisons.Previous;
        // 没有上一周期时不加任何短语：模板是 "{0}%{1}"，空串就是"只报良率"。
        // 这条特意不走本地化资源——XAML 里构造空的 <sys:String> 会抛 MissingMethodException。
        if (!previous.HasData) return string.Empty;

        double delta = summary.YieldPercent - previous.YieldPercent;
        if (Math.Abs(delta) < 0.05)
            return Loc.T("QaConclusionDeltaFlat", ", flat versus the previous period");

        return delta > 0
            ? Loc.F("QaConclusionDeltaUp", ", up {0} pts versus the previous period", FormatPercent(Math.Abs(delta)))
            : Loc.F("QaConclusionDeltaDown", ", down {0} pts versus the previous period", FormatPercent(Math.Abs(delta)));
    }

    /// <summary>
    /// 测量项 → 现场处置建议。写的是"下一步动手查什么"，不是"这个指标是什么"——
    /// 指标含义在术语表和 Tooltip 里，这里只解决"看到这条结论该干什么"。
    /// </summary>
    private static string SuggestionFor(string itemKey) => itemKey switch
    {
        QualityStatisticsKeys.ItemVacuum => Loc.T("QaSuggestVacuum",
            "Start with the sealing fixture and the pressure sensor zero point; if the fixture is fine, check the calibration factors."),
        QualityStatisticsKeys.ItemFlow => Loc.T("QaSuggestFlow",
            "Check that the orifice matches the model and that the fixture seals; confirm the flow unit setting."),
        QualityStatisticsKeys.ItemP2 => Loc.T("QaSuggestP2",
            "Check the intake and sampling line for blockage or leakage."),
        QualityStatisticsKeys.ItemEfficiency => Loc.T("QaSuggestEfficiency",
            "Check the voltage band and the efficiency calculation parameters for this step."),
        QualityStatisticsKeys.ItemPower => Loc.T("QaSuggestPower",
            "Check the supply voltage and the motor load."),
        QualityStatisticsKeys.ItemCurrent => Loc.T("QaSuggestCurrent",
            "Check the supply circuit and whether the motor is stalled."),
        _ => Loc.T("QaSuggestUnknown",
            "Open the NG details and confirm the out-of-limit item unit by unit.")
    };

    private static string FormatPercent(double value)
        => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
}
