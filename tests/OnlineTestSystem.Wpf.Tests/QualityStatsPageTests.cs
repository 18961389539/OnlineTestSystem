using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class QualityStatsPageTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Page_LoadsAndRendersSyntheticSummary()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);

            using var viewModel = new QualityStatsViewModel(repo, service);
            var page = new QualityStatsPageView();
            page.Bind(viewModel);

            // 不落库：直接喂一份统计结果，验证展示层（柱长、状态、文本）能正确铺开
            viewModel.ApplySummary(SampleSummary());

            page.Measure(new Size(1400, 1000));
            page.Arrange(new Rect(0, 0, 1400, 1000));
            page.UpdateLayout();

            Assert.Equal(4, viewModel.GroupOptions.Count);
            Assert.Equal(4, viewModel.StandardOptions.Count);
            Assert.Equal(string.Empty, viewModel.SelectedStandard?.Value);
            Assert.True(viewModel.HasData);
            Assert.Equal("10", viewModel.TotalText);
            Assert.Equal("80.0%", viewModel.YieldText);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.NgSummaryText));
            Assert.Contains("3", viewModel.NgSummaryText);

            Assert.Equal(2, viewModel.Buckets.Count);
            Assert.True(viewModel.Buckets[0].BelowTarget);
            Assert.False(viewModel.Buckets[1].BelowTarget);
            Assert.True(viewModel.Buckets[0].BarWidth.Value > 0);

            Assert.Equal(2, viewModel.NgReasons.Count);
            Assert.Equal(QualityStatisticsKeys.ItemFlow, viewModel.NgReasons[0].Key);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.NgReasons[0].Label));
            Assert.Equal("2", viewModel.NgReasons[0].CountText);

            var capability = Assert.Single(viewModel.Capability);
            Assert.True(capability.IsCapable);
            Assert.Equal("1.50", capability.CpkText);
            Assert.Contains("L/s", capability.MeanText);
            Assert.Contains("L/s", capability.LimitsText);

            Assert.True(viewModel.HasDataHealth);
            Assert.False(viewModel.DataHealthHealthy);
            Assert.True(viewModel.DataHealthWatch);
            Assert.Equal("97.5%", viewModel.DataHealthScoreText);
            Assert.Equal(5, viewModel.DataHealthMetrics.Count);
            Assert.Contains(viewModel.DataHealthMetrics, x =>
                x.NeedsAttention && x.Label == Loc.T("QaDataHealthCapabilitySamples", "Capability samples"));

            Assert.True(viewModel.HasComparisons);
            Assert.Equal(3, viewModel.Comparisons.Count);
            var previous = viewModel.Comparisons[0];
            Assert.Equal("75.0%", previous.YieldText);
            Assert.Equal($"+5.0 {Loc.T("QaUnitPoint", "pt")}", previous.YieldDeltaText);
            Assert.True(previous.YieldImproved);
            Assert.Equal($"-4.0 {Loc.T("QaUnitSecond", "s")}", previous.TaktDeltaText);
            Assert.True(previous.TaktImproved);

            var benchmark = viewModel.Comparisons[2];
            Assert.Equal("95.0%", benchmark.YieldText);
            Assert.Equal("1.33", benchmark.CpkText);
            Assert.True(benchmark.YieldDeclined);
            Assert.True(benchmark.CpkImproved);

            viewModel.TargetYield = 80;
            viewModel.TargetCpk = 1.5;
            benchmark = viewModel.Comparisons[2];
            Assert.Equal("80.0%", benchmark.YieldText);
            Assert.Equal($"0.0 {Loc.T("QaUnitPoint", "pt")}", benchmark.YieldDeltaText);
            Assert.Equal("1.50", benchmark.CpkText);
            Assert.Equal("0.00", benchmark.CpkDeltaText);

            return Task.CompletedTask;
        });

    [Fact]
    public Task TabCommands_SwitchTabsAndCarryAlertModel()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);

            using var viewModel = new QualityStatsViewModel(repo, service);

            viewModel.ModelOptions.Add(new QualityOption<string>("M1", "M1"));
            viewModel.SelectedAlert = new AlertItemView { Id = 1, ModelName = "M1", CanAct = true };

            viewModel.ShowAlertsTabCommand.Execute(null);
            Assert.Equal(1, viewModel.SelectedTabIndex);
            Assert.True(viewModel.HasSelectedAlert);

            viewModel.OpenAlertInsightsCommand.Execute(null);
            Assert.Equal(3, viewModel.SelectedTabIndex);
            Assert.Equal("M1", viewModel.SelectedModel?.Value);

            viewModel.ShowCapabilityTabCommand.Execute(null);
            Assert.Equal(2, viewModel.SelectedTabIndex);

            viewModel.ShowAdvancedTabCommand.Execute(null);
            Assert.Equal(4, viewModel.SelectedTabIndex);

            viewModel.ShowOverviewTabCommand.Execute(null);
            Assert.Equal(0, viewModel.SelectedTabIndex);

            return Task.CompletedTask;
        });

    [Fact]
    public Task Page_SingleBucket_UsesLargeYieldSummary()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);

            using var viewModel = new QualityStatsViewModel(repo, service);
            var sample = SampleSummary();
            var summary = sample with
            {
                Buckets = new[] { sample.Buckets[0] }
            };

            viewModel.ApplySummary(summary);

            Assert.True(viewModel.HasSingleBucket);
            Assert.Equal("60.0%", viewModel.SingleBucketYieldText);
            Assert.Contains("5", viewModel.SingleBucketMetaText);
            Assert.Contains("2", viewModel.SingleBucketNgText);
            Assert.Single(viewModel.Buckets);

            return Task.CompletedTask;
        });

    [Fact]
    public Task Page_ShowsEmptyHintWhenRangeHasNoRecords()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);

            using var viewModel = new QualityStatsViewModel(repo, service);
            var page = new QualityStatsPageView();
            page.Bind(viewModel);

            viewModel.ApplySummary(new QualitySummary(
                From: new DateTime(2026, 12, 4),
                To: new DateTime(2026, 12, 4),
                ModelName: null,
                LineNum: null,
                GroupBy: QualityGroupBy.Day,
                Total: 0,
                Ok: 0,
                Ng: 0,
                NgOccurrences: 0,
                NgWithoutReason: 0,
                TrendDeltaPoints: 0,
                ShiftStartHour: 8,
                ShiftLengthHours: 12,
                Buckets: Array.Empty<QualityBucket>(),
                NgReasons: Array.Empty<NgReasonItem>(),
                Capability: Array.Empty<CapabilityRow>(),
                Takt: new TaktStats(0, 0, 0, 0, 0, 0, 0)));

            page.Measure(new Size(1400, 1000));
            page.Arrange(new Rect(0, 0, 1400, 1000));
            page.UpdateLayout();

            Assert.False(viewModel.HasData);
            Assert.NotEmpty(viewModel.EmptyHint);
            Assert.Empty(viewModel.Buckets);

            return Task.CompletedTask;
        });

    [Fact]
    public Task Page_RendersAlertListAndBadge()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);

            using var viewModel = new QualityStatsViewModel(repo, service);
            var page = new QualityStatsPageView();
            page.Bind(viewModel);

            var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
            var alerts = new[]
            {
                new QualityAlert
                {
                    Id = 1,
                    AlertKey = "BeyondLimits|C3003-B3|Q",
                    Kind = QualityAlertKind.BeyondLimits,
                    Severity = QualityAlertSeverity.Critical,
                    Status = QualityAlertStatus.Open,
                    ModelName = "C3003-B3",
                    ItemKey = QualityStatisticsKeys.ItemFlow,
                    Unit = "L/s",
                    RuleKey = QualityAlertRules.BeyondLimits,
                    DetectedAt = baseTime,
                    LastSeenAt = baseTime,
                    WindowStart = baseTime,
                    WindowEnd = baseTime.AddHours(1),
                    SampleCount = 20,
                    ViolationCount = 1,
                    CenterLine = 50,
                    Ucl = 51,
                    Lcl = 49,
                    Value = 55
                },
                new QualityAlert
                {
                    Id = 2,
                    AlertKey = "NgSpike|C3003-B3|",
                    Kind = QualityAlertKind.NgSpike,
                    Severity = QualityAlertSeverity.Critical,
                    Status = QualityAlertStatus.Resolved,
                    ModelName = "C3003-B3",
                    RuleKey = QualityAlertRules.NgRun,
                    DetectedAt = baseTime,
                    LastSeenAt = baseTime,
                    WindowStart = baseTime,
                    WindowEnd = baseTime,
                    SampleCount = 10,
                    ViolationCount = 3
                }
            };

            viewModel.ApplyAlerts(alerts, new QualityAlertSummary(1, 0, 0, 2));

            page.Measure(new Size(1400, 1200));
            page.Arrange(new Rect(0, 0, 1400, 1200));
            page.UpdateLayout();

            Assert.True(viewModel.HasAlerts);
            Assert.True(viewModel.HasOpenAlert);
            Assert.True(viewModel.HasCriticalAlert);
            Assert.Equal(2, viewModel.Alerts.Count);
            Assert.Contains("1", viewModel.AlertBadgeText);
            Assert.False(string.IsNullOrWhiteSpace(viewModel.AlertSummaryText));

            var beyond = viewModel.Alerts[0];
            Assert.True(beyond.IsCritical);
            Assert.True(beyond.IsOpen);
            Assert.True(beyond.CanAct);
            Assert.True(beyond.IsChartable);
            Assert.False(string.IsNullOrWhiteSpace(beyond.RuleText));
            Assert.True(viewModel.SelectedAlert?.Id == 1);

            var resolved = viewModel.Alerts[1];
            Assert.True(resolved.IsResolved);
            Assert.False(resolved.CanAct);
            Assert.False(resolved.IsChartable);

            return Task.CompletedTask;
        });

    [Fact]
    public Task DrilldownCommands_PreserveStatisticsContext()
        => ui.RunAsync(async () =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);
            using var viewModel = new QualityStatsViewModel(repo, service);

            QualityDrilldownRequest? request = null;
            viewModel.DrilldownRequested = value =>
            {
                request = value;
                return Task.CompletedTask;
            };
            viewModel.ApplySummary(SampleSummary());

            await viewModel.DrillDownBucketCommand.ExecuteAsync(viewModel.Buckets[0]);
            Assert.NotNull(request);
            Assert.Equal(QualityDrilldownSource.Bucket, request.Source);
            Assert.Equal(new DateTime(2026, 12, 4, 8, 0, 0), request.FromInclusive);
            Assert.Equal(new DateTime(2026, 12, 5, 8, 0, 0), request.ToExclusive);
            Assert.Equal("US", request.Standard);

            await viewModel.DrillDownNgReasonCommand.ExecuteAsync(viewModel.NgReasons[0]);
            Assert.NotNull(request);
            Assert.Equal(QualityDrilldownSource.NgReason, request.Source);
            Assert.Equal("NG", request.Result);
            Assert.Equal(QualityStatisticsKeys.ItemFlow, request.ItemKey);
            Assert.True(request.ItemMustBeNg);
            Assert.Equal("US", request.Standard);

            await viewModel.DrillDownCapabilityCommand.ExecuteAsync(Assert.Single(viewModel.Capability));
            Assert.NotNull(request);
            Assert.Equal(QualityDrilldownSource.Capability, request.Source);
            Assert.Equal("C3003-B3", request.ModelName);
            Assert.Equal("SPEC-1", request.SpecVersionKey);
            Assert.Equal("US", request.Standard);

            var alertStart = new DateTime(2026, 12, 4, 9, 0, 0);
            var alert = new QualityAlert
            {
                Id = 9,
                AlertKey = "NgSpike|M|",
                Kind = QualityAlertKind.NgSpike,
                Severity = QualityAlertSeverity.Critical,
                ModelName = "M",
                RuleKey = QualityAlertRules.NgRun,
                WindowStart = alertStart,
                WindowEnd = alertStart.AddMinutes(5),
                SampleCount = 3,
                ViolationCount = 3
            };
            viewModel.ApplyAlerts(new[] { alert }, new QualityAlertSummary(1, 0, 0, 1));
            await viewModel.DrillDownAlertHistoryCommand.ExecuteAsync(null);

            Assert.NotNull(request);
            Assert.Equal(QualityDrilldownSource.Alert, request.Source);
            Assert.Equal("NG", request.Result);
            Assert.Equal("US", request.Standard);
            Assert.Equal(alertStart, request.FromInclusive);
            Assert.True(request.ToExclusive > alert.WindowEnd);
        });

    /// <summary>
    /// 周期对比表随数据晚到（先显示加载态/空态，再铺对比结果）时，固定列宽不能被压成 DataGrid 的最小 20px：
    /// 否则表头会缩没、各行数字挤成一团，在 110% 缩放下几乎不可读。
    /// </summary>
    [Fact]
    public Task ComparisonGrid_LateArrivingResults_KeepReadableColumnWidths()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);
            using var viewModel = new QualityStatsViewModel(repo, service);
            var page = new QualityStatsPageView();
            page.Bind(viewModel);

            // 首次布局：尚无统计结果，对比表尚未显示
            page.Measure(new Size(1400, 1100));
            page.Arrange(new Rect(0, 0, 1400, 1100));
            page.UpdateLayout();

            // 数据晚到后再次布局
            viewModel.ApplySummary(SampleSummary());
            page.Measure(new Size(1400, 1100));
            page.Arrange(new Rect(0, 0, 1400, 1100));
            page.UpdateLayout();
            page.UpdateLayout();

            var grid = VisualDescendants(page).OfType<DataGrid>()
                .Single(g => ReferenceEquals(g.ItemsSource, viewModel.Comparisons));
            Assert.True(grid.ActualWidth > 800, $"comparison grid collapsed: {grid.ActualWidth:0.0}");
            Assert.True(grid.Columns[0].ActualWidth >= 200, $"first column collapsed: {grid.Columns[0].ActualWidth:0.0}");
            // 良率差列 112（110% 字号下要容纳 "-1.5 个百分点"），其余数值列不小于各自设定宽度。
            Assert.True(grid.Columns[3].ActualWidth >= 112, $"yield delta column collapsed: {grid.Columns[3].ActualWidth:0.0}");
            for (int i = 1; i < grid.Columns.Count; i++)
            {
                if (i == 3) continue;
                Assert.True(grid.Columns[i].ActualWidth >= grid.Columns[i].Width.Value - 0.5,
                    $"column {i} collapsed: actual={grid.Columns[i].ActualWidth:0.0}, width={grid.Columns[i].Width.Value:0.0}");
            }

            return Task.CompletedTask;
        });

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in VisualDescendants(child))
                yield return descendant;
        }
    }

    /// <summary>
    /// KPI 卡片的节拍必须用紧凑写法：卡片只有 186px，"5 min 52 s" 会被省略号吃掉秒
    /// （UI 走查里实际出现过 "5 min 5…"）。完整文案仍保留在 Tooltip 用的长格式里。
    /// </summary>
    [Theory]
    [InlineData(352, "5:52")]
    [InlineData(45, "45 秒")]
    [InlineData(3920, "1:05:20")]
    [InlineData(0, "—")]
    public Task TaktKpi_UsesCompactFormat(double averageSeconds, string expected)
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);
            using var viewModel = new QualityStatsViewModel(repo, service);

            var sample = SampleSummary();
            viewModel.ApplySummary(sample with
            {
                Takt = new TaktStats(9, averageSeconds, averageSeconds, averageSeconds, 0, 0, 120)
            });

            Assert.Equal(expected, viewModel.TaktAverageCompactText);
            return Task.CompletedTask;
        });

    private static QualitySummary SampleSummary()
    {
        var start = new DateTime(2026, 12, 4, 8, 0, 0);

        var buckets = new[]
        {
            new QualityBucket("202612040800", "12-04", start, start.AddDays(1), 5, 3, 2),
            new QualityBucket("202612050800", "12-05", start.AddDays(1), start.AddDays(2), 5, 5, 0)
        };

        var reasons = new[]
        {
            new NgReasonItem(QualityStatisticsKeys.ItemFlow, 2, 66.7, 66.7),
            new NgReasonItem(QualityStatisticsKeys.ItemPower, 1, 33.3, 100.0)
        };

        var capability = new[]
        {
            new CapabilityRow(
                ModelName: "C3003-B3",
                ItemKey: QualityStatisticsKeys.ItemFlow,
                Count: 40,
                Mean: 50,
                StdDevOverall: 0.5,
                SigmaWithin: 0.4,
                Lsl: 40,
                Usl: 60,
                Cp: 1.5,
                Cpk: 1.5,
                Pp: 1.4,
                Ppk: 1.4,
                EnoughSamples: true,
                Unit: "L/s",
                SpecFrom: start,
                SpecVersionKey: "SPEC-1")
        };

        return new QualitySummary(
            From: start,
            To: start,
            ModelName: null,
            LineNum: null,
            GroupBy: QualityGroupBy.Day,
            Total: 10,
            Ok: 8,
            Ng: 2,
            NgOccurrences: 3,
            NgWithoutReason: 0,
            TrendDeltaPoints: 40,
            ShiftStartHour: 8,
            ShiftLengthHours: 12,
            Buckets: buckets,
            NgReasons: reasons,
            Capability: capability,
            Takt: new TaktStats(9, 30, 30, 45, 1, 900, 120))
        {
            DataHealth = new QualityDataHealth(
                TotalRecords: 10,
                TraceableRecords: 10,
                ValidSnapshotRecords: 9,
                MissingSnapshotRecords: 1,
                InvalidSnapshotRecords: 0,
                UsableEnvironmentRecords: 10,
                NgRecords: 2,
                LocatedNgRecords: 2,
                CapabilitySeries: 4,
                SufficientCapabilitySeries: 3),
            Comparisons = new QualityComparisonSummary(
                Current: new QualityPeriodMetrics(
                    start, start, 10, 8, 2, 1.50, 30, 1),
                Previous: new QualityPeriodMetrics(
                    start.AddDays(-7), start.AddDays(-6), 8, 6, 2, 1.00, 34, 1),
                YearAgo: new QualityPeriodMetrics(
                    new DateTime(2025, 12, 4), new DateTime(2025, 12, 5), 10, 10, 0, 1.80, 28, 1)),
            Standard = "US"
        };
    }

    /// <summary>页面冒烟测试不落库：工厂只用于构造服务，不打开连接。</summary>
    private sealed class InMemoryDbFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options;

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
