using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Controls;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 质量页 P2 维护性回归：
/// · 页签已拆分到独立视图，且页签数量与 Ctrl+数字快捷键数量一致；
/// · 完整结果直接铺开（ApplySummary）与分层加载（ApplyOverview/ApplyTrend/...）口径一致；
/// · 每个页签有“本页回答什么”的可见提示（三语齐全由 LocalizationTests 守）。
/// </summary>
[Collection(WpfCollection.Name)]
public class QualityStatsP2Tests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task QualityTabs_AreSplitIntoViews_AndMatchShortcutCount()
        => ui.RunAsync(() =>
        {
            var page = new QualityStatsPageView();
            var tabControl = page.FindName("QualityTabControl") as TabControl;
            Assert.NotNull(tabControl);

            var keys = ShortcutCatalog.All.Single(d => d.Id == ShortcutIds.QualityTabs).Keys;
            Assert.Equal(keys.Count, tabControl!.Items.Count);

            var tabs = tabControl.Items.Cast<TabItem>().ToList();
            Assert.IsType<QualityOverviewView>(tabs[0].Content);
            Assert.IsType<QualityAlertsView>(tabs[1].Content);
            Assert.IsType<QualityCapabilityView>(tabs[2].Content);

            // 每个页签视图都声明了“本页回答”提示对应的资源键。
            Assert.Equal("QaTabPurposeOverview", ReadPurposeKey(tabs[0].Content));
            Assert.Equal("QaTabPurposeAlerts", ReadPurposeKey(tabs[1].Content));
            Assert.Equal("QaTabPurposeCapability", ReadPurposeKey(tabs[2].Content));
            Assert.Equal("QaTabPurposeInsights", ReadPurposeKey(new QualityInsightsView()));
            Assert.Equal("QaTabPurposeAdvanced", ReadPurposeKey(new QualityAdvancedView()));
            Assert.Equal("QaTabPurposeSpc", ReadPurposeKey(new QualitySpcView()));
            Assert.Equal("QaTabPurposeCurve", ReadPurposeKey(new QualityCurveView()));

            foreach (string key in new[]
                     {
                         "QaTabPurposeOverview", "QaTabPurposeAlerts", "QaTabPurposeCapability",
                         "QaTabPurposeInsights", "QaTabPurposeAdvanced", "QaTabPurposeSpc", "QaTabPurposeCurve"
                     })
            {
                Assert.False(string.IsNullOrWhiteSpace(Loc.T(key, string.Empty)), $"缺少文案键 {key}");
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task ApplySummary_MatchesLayeredApplyPath()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            var summary = SampleSummary();

            using var direct = new QualityStatsViewModel(
                new OnlineTestRepository(new InMemoryDbFactory()),
                new QualityStatisticsService(new InMemoryDbFactory()));
            direct.ApplySummary(summary);

            using var layered = new QualityStatsViewModel(
                new OnlineTestRepository(new InMemoryDbFactory()),
                new QualityStatisticsService(new InMemoryDbFactory()));
            layered.ApplyOverview(new QualityOverview(
                summary.From, summary.To, summary.ModelName, summary.LineNum, summary.GroupBy,
                summary.Standard, summary.ShiftStartHour, summary.ShiftLengthHours,
                summary.Total, summary.Ok, summary.Ng));
            layered.ApplyTrend(new QualityTrendData(
                summary.Buckets, summary.TrendDeltaPoints, summary.Total, summary.Ok, summary.Ng));
            layered.ApplyNgAnalysis(new QualityNgAnalysis(
                summary.NgReasons, summary.NgOccurrences, summary.NgWithoutReason, summary.Takt));
            layered.ApplyCapabilityLayer(summary.Capability);
            layered.ApplyDataHealthLayer(summary.DataHealth);
            layered.ApplyComparisonLayer(summary.Comparisons);

            Assert.Equal(direct.TotalText, layered.TotalText);
            Assert.Equal(direct.OkText, layered.OkText);
            Assert.Equal(direct.NgText, layered.NgText);
            Assert.Equal(direct.YieldText, layered.YieldText);
            Assert.Equal(direct.YieldBelowTarget, layered.YieldBelowTarget);
            Assert.Equal(direct.TrendText, layered.TrendText);
            Assert.Equal(direct.NgDetailText, layered.NgDetailText);
            Assert.Equal(direct.NgSummaryText, layered.NgSummaryText);
            Assert.Equal(direct.RangeText, layered.RangeText);
            Assert.Equal(direct.TaktAverageText, layered.TaktAverageText);
            Assert.Equal(direct.TaktMedianText, layered.TaktMedianText);
            Assert.Equal(direct.IdleText, layered.IdleText);
            Assert.Equal(direct.BucketScaleHint, layered.BucketScaleHint);
            Assert.Equal(direct.BucketCountText, layered.BucketCountText);
            Assert.Equal(direct.HasSingleBucket, layered.HasSingleBucket);

            Assert.Equal(direct.Buckets.Count, layered.Buckets.Count);
            for (int i = 0; i < direct.Buckets.Count; i++)
            {
                Assert.Equal(direct.Buckets[i].CountText, layered.Buckets[i].CountText);
                Assert.Equal(direct.Buckets[i].DeltaText, layered.Buckets[i].DeltaText);
                Assert.Equal(direct.Buckets[i].BarWidth, layered.Buckets[i].BarWidth);
                Assert.Equal(direct.Buckets[i].BelowTarget, layered.Buckets[i].BelowTarget);
            }

            Assert.Equal(direct.NgReasonCountText, layered.NgReasonCountText);
            Assert.Equal(direct.NgReasons.Count, layered.NgReasons.Count);
            Assert.Equal(direct.CapabilityCountText, layered.CapabilityCountText);
            Assert.Equal(direct.Capability.Count, layered.Capability.Count);
            for (int i = 0; i < direct.Capability.Count; i++)
            {
                Assert.Equal(direct.Capability[i].StatusText, layered.Capability[i].StatusText);
                Assert.Equal(direct.Capability[i].CpkText, layered.Capability[i].CpkText);
                Assert.Equal(direct.Capability[i].IsCapable, layered.Capability[i].IsCapable);
                Assert.Equal(direct.Capability[i].IsMarginal, layered.Capability[i].IsMarginal);
                Assert.Equal(direct.Capability[i].IsInsufficient, layered.Capability[i].IsInsufficient);
            }

            Assert.Equal(direct.HasDataHealth, layered.HasDataHealth);
            Assert.Equal(direct.DataHealthScoreText, layered.DataHealthScoreText);
            Assert.Equal(direct.DataHealthStatusText, layered.DataHealthStatusText);
            Assert.Equal(direct.DataHealthMetrics.Count, layered.DataHealthMetrics.Count);

            Assert.Equal(direct.HasComparisons, layered.HasComparisons);
            Assert.Equal(direct.Comparisons.Count, layered.Comparisons.Count);
            for (int i = 0; i < direct.Comparisons.Count; i++)
            {
                Assert.Equal(direct.Comparisons[i].TitleText, layered.Comparisons[i].TitleText);
                Assert.Equal(direct.Comparisons[i].YieldDeltaText, layered.Comparisons[i].YieldDeltaText);
                Assert.Equal(direct.Comparisons[i].CpkDeltaText, layered.Comparisons[i].CpkDeltaText);
                Assert.Equal(direct.Comparisons[i].TaktDeltaText, layered.Comparisons[i].TaktDeltaText);
            }

            Assert.Equal(direct.EmptyActionText, layered.EmptyActionText);
            Assert.Equal(direct.Conclusion.Tone, layered.Conclusion.Tone);
            Assert.Equal(direct.Conclusion.Headline, layered.Conclusion.Headline);
            Assert.Equal(direct.Conclusion.Detail, layered.Conclusion.Detail);
        });

    /// <summary>每个质量视图根元素 Tag 标记了“本页回答什么”提示的资源键，用于防止后续拆分时遗漏。</summary>
    private static string ReadPurposeKey(object view)
        => view is FrameworkElement { Tag: string tag } ? tag : string.Empty;

    private static QualitySummary SampleSummary()
    {
        var start = new DateTime(2026, 12, 4, 8, 0, 0);
        var buckets = new[]
        {
            new QualityBucket("202612040800", "12-04", start, start.AddDays(1), 100, 95, 5),
            new QualityBucket("202612050800", "12-05", start.AddDays(1), start.AddDays(2), 100, 99, 1)
        };
        var reasons = new[]
        {
            new NgReasonItem(QualityStatisticsKeys.ItemFlow, 4, 66.7, 66.7),
            new NgReasonItem(QualityStatisticsKeys.ItemPower, 2, 33.3, 100.0)
        };
        var capability = new[]
        {
            new CapabilityRow(
                "C3003-B3", QualityStatisticsKeys.ItemFlow, 60, 50, 0.5, 0.4, 40, 60,
                1.5, 1.5, 1.4, 1.4, true, "L/s", start, "SPEC-1"),
            new CapabilityRow(
                "C3003-B3", QualityStatisticsKeys.ItemVacuum, 60, 20, 1, 1, 0, 50,
                0.9, 0.72, 0.9, 0.72, true, "kPa", start, "SPEC-1")
        };
        return new QualitySummary(
            From: start,
            To: start.AddDays(1),
            ModelName: "C3003-B3",
            LineNum: 1,
            GroupBy: QualityGroupBy.Day,
            Total: 200,
            Ok: 194,
            Ng: 6,
            NgOccurrences: 6,
            NgWithoutReason: 0,
            TrendDeltaPoints: 4,
            ShiftStartHour: 8,
            ShiftLengthHours: 12,
            Buckets: buckets,
            NgReasons: reasons,
            Capability: capability,
            Takt: new TaktStats(20, 352, 350, 420, 1, 900, 12))
        {
            Standard = "US",
            DataHealth = new QualityDataHealth(200, 200, 198, 2, 0, 200, 6, 6, 2, 2),
            Comparisons = new QualityComparisonSummary(
                Current: new QualityPeriodMetrics(start, start.AddDays(1), 200, 194, 6, 0.72, 352, 2),
                Previous: new QualityPeriodMetrics(start.AddDays(-2), start.AddDays(-1), 180, 171, 9, 1.0, 400, 2),
                YearAgo: new QualityPeriodMetrics(start.AddYears(-1), start.AddYears(-1).AddDays(1), 200, 190, 10, 1.8, 300, 2))
        };
    }

    private sealed class InMemoryDbFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options;

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
