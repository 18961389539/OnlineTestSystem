using System.Windows;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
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
                LimitsFromSnapshot: true,
                EnoughSamples: true,
                Unit: "L/s")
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
            Takt: new TaktStats(9, 30, 30, 45, 1, 900, 120));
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
