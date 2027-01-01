using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 质量页「一句话结论」的规则契约。
/// <para>
/// 文案本身随语言变，所以断言只看三类东西：语义色档、钻取能力、以及
/// <b>占位符是否都被填掉</b>——模板参数对不上时界面会露出 <c>{0}</c>，
/// 这是这类模板拼接最容易犯又最难被肉眼发现的错。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class QualityConclusionBuilderTests(WpfDispatcherFixture ui)
{
    private static readonly Func<string, string> Labels = key => key switch
    {
        QualityStatisticsKeys.ItemVacuum => "Max vacuum",
        QualityStatisticsKeys.ItemFlow => "Air flow",
        _ => key
    };

    [Fact]
    public Task NoRecords_ReportsNoDataTone() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var conclusion = QualityConclusionBuilder.Build(Summary(total: 0, ok: 0, ng: 0), Labels, 95);

        Assert.Equal(QualityConclusionTone.NoData, conclusion.Tone);
        Assert.False(conclusion.HasNgFocus);
        Assert.Null(conclusion.TopNgKey);
        AssertNoPlaceholder(conclusion);
        Assert.False(string.IsNullOrWhiteSpace(conclusion.Headline));
    });

    [Fact]
    public Task NullSummary_DoesNotThrow() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var conclusion = QualityConclusionBuilder.Build(null, Labels, 95);

        Assert.Equal(QualityConclusionTone.NoData, conclusion.Tone);
        AssertNoPlaceholder(conclusion);
    });

    [Fact]
    public Task NoNg_IsGoodTone_AndNotDrillable() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var conclusion = QualityConclusionBuilder.Build(
            Summary(total: 200, ok: 200, ng: 0), Labels, 95);

        Assert.Equal(QualityConclusionTone.Good, conclusion.Tone);
        Assert.False(conclusion.HasNgFocus);
        Assert.Contains("100.0", conclusion.Headline, StringComparison.Ordinal);
        AssertNoPlaceholder(conclusion);
    });

    [Fact]
    public Task NgBelowTarget_IsBadTone_AndDrillsIntoTopReason() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var summary = Summary(
            total: 250, ok: 242, ng: 8,
            reasons: [new NgReasonItem(QualityStatisticsKeys.ItemVacuum, 5, 62.5, 62.5),
                      new NgReasonItem(QualityStatisticsKeys.ItemFlow, 3, 37.5, 100.0)]);

        var conclusion = QualityConclusionBuilder.Build(summary, Labels, targetYield: 98);

        Assert.Equal(QualityConclusionTone.Bad, conclusion.Tone);
        Assert.True(conclusion.HasNgFocus);
        Assert.Equal(QualityStatisticsKeys.ItemVacuum, conclusion.TopNgKey);
        // 结论里必须出现最高占比那一项，且带上占比数字
        Assert.Contains("Max vacuum", conclusion.Headline, StringComparison.Ordinal);
        Assert.Contains("62.5", conclusion.Headline, StringComparison.Ordinal);
        AssertNoPlaceholder(conclusion);
    });

    [Fact]
    public Task NgButTargetReached_IsWatchTone() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var summary = Summary(
            total: 1000, ok: 985, ng: 15,
            reasons: [new NgReasonItem(QualityStatisticsKeys.ItemFlow, 15, 100.0, 100.0)]);

        var conclusion = QualityConclusionBuilder.Build(summary, Labels, targetYield: 95);

        // 98.5% ≥ 95%：良率达标但仍有不良，属于"关注"而不是"风险"。
        Assert.Equal(QualityConclusionTone.Watch, conclusion.Tone);
        Assert.Equal(QualityStatisticsKeys.ItemFlow, conclusion.TopNgKey);
    });

    [Fact]
    public Task UnidentifiedNg_IsNotDrillable_ButStillExplainsWhy() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var summary = Summary(
            total: 100, ok: 90, ng: 10,
            reasons: [new NgReasonItem(QualityStatisticsKeys.UnknownReason, 10, 100.0, 100.0)]);

        var conclusion = QualityConclusionBuilder.Build(summary, Labels, targetYield: 98);

        // 钻进去查不到东西，所以不给按钮——但必须说明"定位不到超差项"这个事实。
        Assert.False(conclusion.HasNgFocus);
        Assert.False(string.IsNullOrWhiteSpace(conclusion.Detail));
        AssertNoPlaceholder(conclusion);
    });

    [Fact]
    public Task NgWithoutReasons_FallsBackToWatchWithHint() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var conclusion = QualityConclusionBuilder.Build(
            Summary(total: 100, ok: 97, ng: 3), Labels, targetYield: 98);

        Assert.Equal(QualityConclusionTone.Watch, conclusion.Tone);
        Assert.False(conclusion.HasNgFocus);
        Assert.False(string.IsNullOrWhiteSpace(conclusion.Detail));
        AssertNoPlaceholder(conclusion);
    });

    [Fact]
    public Task WeakCapability_IsMentionedInDetail() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var summary = Summary(
            total: 100, ok: 90, ng: 10,
            reasons: [new NgReasonItem(QualityStatisticsKeys.ItemVacuum, 10, 100.0, 100.0)],
            capability: [Capability(QualityStatisticsKeys.ItemVacuum, cpk: 0.72),
                         Capability(QualityStatisticsKeys.ItemFlow, cpk: 1.45)]);

        var conclusion = QualityConclusionBuilder.Build(summary, Labels, targetYield: 98);

        // 只有 1 项 Cpk < 1.0，数字必须出现在建议里，且不能是没填的占位符
        Assert.Contains("1", conclusion.Detail, StringComparison.Ordinal);
        AssertNoPlaceholder(conclusion);
    });

    [Fact]
    public Task WeakCapability_FollowsTargetCpk() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var summary = Summary(
            total: 100, ok: 90, ng: 10,
            reasons: [new NgReasonItem(QualityStatisticsKeys.ItemVacuum, 10, 100.0, 100.0)],
            capability: [Capability(QualityStatisticsKeys.ItemVacuum, cpk: 0.72),
                         Capability(QualityStatisticsKeys.ItemFlow, cpk: 1.45)]);

        var atDefault = QualityConclusionBuilder.Build(summary, Labels, targetYield: 98);
        var strict = QualityConclusionBuilder.Build(summary, Labels, targetYield: 98, targetCpk: 1.5);

        // 默认目标 1.33：只有 0.72 不足；目标提到 1.50 后 1.45 也算不足，且阈值随文案更新。
        Assert.Contains("1", atDefault.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("1.50", atDefault.Detail, StringComparison.Ordinal);
        Assert.Contains("2", strict.Detail, StringComparison.Ordinal);
        Assert.Contains("1.5", strict.Detail, StringComparison.Ordinal);
        AssertNoPlaceholder(strict);
    });

    [Fact]
    public Task YieldDelta_IsExpressedRelativeToPreviousPeriod() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var withDrop = Summary(
            total: 100, ok: 90, ng: 10,
            reasons: [new NgReasonItem(QualityStatisticsKeys.ItemVacuum, 10, 100.0, 100.0)],
            previous: Metrics(total: 100, ok: 96));
        var flat = Summary(
            total: 100, ok: 90, ng: 10,
            reasons: [new NgReasonItem(QualityStatisticsKeys.ItemVacuum, 10, 100.0, 100.0)],
            previous: Metrics(total: 100, ok: 90));

        var down = QualityConclusionBuilder.Build(withDrop, Labels, 98);
        var unchanged = QualityConclusionBuilder.Build(flat, Labels, 98);

        // 下降 6 个点的句子必须比"持平"长（多一段环比短语），说明环比确实被说出来了
        Assert.True(down.Headline.Length > unchanged.Headline.Length,
            $"环比未被表达：down='{down.Headline}' flat='{unchanged.Headline}'");
        AssertNoPlaceholder(down);
        AssertNoPlaceholder(unchanged);
    });

    [Fact]
    public Task NoPreviousPeriod_LeavesHeadlineWithoutDelta() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;

        var withoutBaseline = QualityConclusionBuilder.Build(
            Summary(total: 100, ok: 90, ng: 10,
                reasons: [new NgReasonItem(QualityStatisticsKeys.ItemVacuum, 10, 100.0, 100.0)]),
            Labels, 98);

        AssertNoPlaceholder(withoutBaseline);
        Assert.DoesNotContain("pts", withoutBaseline.Headline, StringComparison.Ordinal);
    });

    /// <summary>模板占位符没被填掉是这类拼接最典型的缺陷，所有用例统一检查。</summary>
    private static void AssertNoPlaceholder(QualityConclusion conclusion)
    {
        Assert.DoesNotContain("{0}", conclusion.Headline, StringComparison.Ordinal);
        Assert.DoesNotContain("{1}", conclusion.Headline, StringComparison.Ordinal);
        Assert.DoesNotContain("{2}", conclusion.Headline, StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", conclusion.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("{1}", conclusion.Detail, StringComparison.Ordinal);
    }

    private static QualityPeriodMetrics Metrics(int total, int ok)
        => new(DateTime.Today.AddDays(-2), DateTime.Today.AddDays(-1), total, ok, total - ok,
            null, null, 0);

    private static CapabilityRow Capability(string key, double cpk)
        => new(ModelName: "C3003-B3",
            ItemKey: key,
            Count: 60,
            Mean: 0,
            StdDevOverall: 1,
            SigmaWithin: 1,
            Lsl: 1,
            Usl: 10,
            Cp: cpk,
            Cpk: cpk,
            Pp: cpk,
            Ppk: cpk,
            EnoughSamples: true);

    private static QualitySummary Summary(
        int total, int ok, int ng,
        IReadOnlyList<NgReasonItem>? reasons = null,
        IReadOnlyList<CapabilityRow>? capability = null,
        QualityPeriodMetrics? previous = null)
    {
        var summary = new QualitySummary(
            From: DateTime.Today.AddDays(-6),
            To: DateTime.Today,
            ModelName: "C3003-B3",
            LineNum: 1,
            GroupBy: QualityGroupBy.Day,
            Total: total,
            Ok: ok,
            Ng: ng,
            NgOccurrences: ng,
            NgWithoutReason: 0,
            TrendDeltaPoints: 0,
            ShiftStartHour: 8,
            ShiftLengthHours: 10,
            Buckets: Array.Empty<QualityBucket>(),
            NgReasons: reasons ?? Array.Empty<NgReasonItem>(),
            Capability: capability ?? Array.Empty<CapabilityRow>(),
            Takt: new TaktStats(0, 0, 0, 0, 0, 0, 0));

        return previous is null
            ? summary
            : summary with { Comparisons = QualityComparisonSummary.Empty with { Previous = previous } };
    }
}
