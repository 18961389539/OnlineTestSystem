using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 质量页 P1 回归：
/// · 加载反馈（busy 状态、上次刷新时间、对比按钮计算态与占位提示）；
/// · 分层并行落地（慢层不挡已完成的层）与预警后台扫描；
/// · 筛选防抖 / 预设只查一次 / 子分析取消令牌；
/// · 趋势柱按目标区间放大并标出与目标差值、空态一键动作；
/// · 预警状态筛选、截断提示；
/// · 本地化单位与未知标签兜底。
/// </summary>
[Collection(WpfCollection.Name)]
public class QualityStatsP1Tests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task RapidFilterChanges_DebounceToSingleRefresh_AndPresetRefreshesOnce()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_p1_debounce_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                }

                var service = new FakeStatsService();
                var repo = new OnlineTestRepository(factory);
                using var vm = new QualityStatsViewModel(repo, service);
                await vm.ActivateAsync();
                await WaitUntilAsync(() => !vm.IsBusy && service.OverviewCalls == 1);

                // 300ms 防抖窗口内连续改 4 个筛选，只应触发一次查询。
                int beforeBurst = service.OverviewCalls;
                var day = new DateTime(2026, 12, 4);
                vm.FromDate = day.AddDays(-3);
                vm.ToDate = day;
                vm.SelectedGroup = vm.GroupOptions.First(x => x.Value == QualityGroupBy.Shift);
                vm.SelectedStandard = vm.StandardOptions.First(x => x.Value == "US");
                await WaitUntilAsync(() => service.OverviewCalls > beforeBurst && !vm.IsBusy);
                await Task.Delay(450);
                Assert.Equal(beforeBurst + 1, service.OverviewCalls);

                // 预设按钮同时改两个日期：只保留末尾一次显式刷新。
                int beforePreset = service.OverviewCalls;
                await vm.ApplyPresetCommand.ExecuteAsync("30");
                Assert.Equal(beforePreset + 1, service.OverviewCalls);
                Assert.Equal(DateTime.Today, vm.ToDate.Date);
                Assert.Equal(DateTime.Today.AddDays(-29), vm.FromDate.Date);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task SlowTrend_DoesNotBlockNgLayer_AndFreshnessIsRecorded()
        => ui.RunAsync(async () =>
        {
            var service = new FakeStatsService();
            var trendGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.TrendHandler = async _ =>
            {
                await trendGate.Task;
                return new QualityTrendData(Array.Empty<QualityBucket>(), 0, 10, 9, 1);
            };
            service.NgHandler = _ => Task.FromResult(new QualityNgAnalysis(
                new[] { new NgReasonItem(QualityStatisticsKeys.ItemFlow, 1, 100.0, 100.0) },
                1, 0, new TaktStats(0, 0, 0, 0, 0, 0, 0)));

            var vm = new QualityStatsViewModel(new OnlineTestRepository(new InMemoryDbFactory()), service)
            {
                FromDate = new DateTime(2026, 12, 4),
                ToDate = new DateTime(2026, 12, 4)
            };

            var refresh = vm.RefreshAsync();
            // 趋势被闸门挡住时，NG 层已经完成并套用界面。
            await WaitUntilAsync(() => vm.NgReasons.Count == 1);
            Assert.False(refresh.IsCompleted);
            Assert.True(vm.IsBusy);

            trendGate.SetResult(true);
            await refresh;
            Assert.False(vm.IsBusy);
            Assert.True(vm.HasLastRefreshed);
            Assert.Contains(":", vm.LastRefreshedText, StringComparison.Ordinal);
            Assert.Contains("上次刷新", vm.LastRefreshedText, StringComparison.Ordinal);
        });

    [Fact]
    public Task Comparison_ShowsLoadingState_AndPlaceholderUntilCalculated()
        => ui.RunAsync(async () =>
        {
            var service = new FakeStatsService();
            var comparisonGate = new TaskCompletionSource<QualityComparisonSummary>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            service.ComparisonHandler = _ => comparisonGate.Task;

            var vm = new QualityStatsViewModel(new OnlineTestRepository(new InMemoryDbFactory()), service)
            {
                FromDate = new DateTime(2026, 12, 4),
                ToDate = new DateTime(2026, 12, 4)
            };
            await vm.RefreshAsync();

            Assert.False(vm.HasComparisons);
            Assert.True(vm.ShowComparisonPlaceholder);
            Assert.Equal(Loc.T("BtnQueryComparison", "Query comparison"), vm.ComparisonButtonText);

            var load = vm.LoadComparisonCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.IsComparisonLoading);
            Assert.False(vm.ShowComparisonPlaceholder);
            Assert.Equal(Loc.T("BtnQueryComparisonBusy", "Calculating..."), vm.ComparisonButtonText);

            comparisonGate.SetResult(QualityComparisonSummary.Empty);
            await load;
            Assert.False(vm.IsComparisonLoading);
            Assert.True(vm.HasComparisons);
            Assert.False(vm.ShowComparisonPlaceholder);
            Assert.Equal(Loc.T("BtnQueryComparison", "Query comparison"), vm.ComparisonButtonText);
        });

    [Fact]
    public Task TrendBars_ZoomToTargetBand_ShowDeltaAndEmptyAction()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            var vm = new QualityStatsViewModel(
                new OnlineTestRepository(new InMemoryDbFactory()),
                new QualityStatisticsService(new InMemoryDbFactory()));
            var start = new DateTime(2026, 12, 4);

            var summary = SampleSummary() with
            {
                Buckets = new[]
                {
                    new QualityBucket("b1", "12-04", start, start.AddDays(1), 1000, 955, 45),
                    new QualityBucket("b2", "12-05", start.AddDays(1), start.AddDays(2), 1000, 990, 10),
                    new QualityBucket("b3", "12-06", start.AddDays(2), start.AddDays(3), 1000, 930, 70)
                }
            };
            vm.ApplySummary(summary);

            // 目标 95 → 刻度下限 90：(yield-90)/10。
            Assert.Equal(0.55, vm.Buckets[0].BarWidth.Value, 2);
            Assert.Equal(0.90, vm.Buckets[1].BarWidth.Value, 2);
            Assert.Equal(0.30, vm.Buckets[2].BarWidth.Value, 2);
            Assert.Contains("+0.5", vm.Buckets[0].DeltaText, StringComparison.Ordinal);
            Assert.Contains("-2.0", vm.Buckets[2].DeltaText, StringComparison.Ordinal);
            Assert.True(vm.Buckets[2].BelowTarget);
            Assert.Contains("90", vm.BucketScaleHint, StringComparison.Ordinal);

            // 目标调高：原本达标的桶也变为低于目标，差值与刻度随之更新。
            vm.TargetYield = 97;
            Assert.True(vm.Buckets[0].BelowTarget);
            Assert.Contains("-1.5", vm.Buckets[0].DeltaText, StringComparison.Ordinal);
            Assert.Contains("97", vm.BucketScaleHint, StringComparison.Ordinal);

            // 空态动作文案随机型筛选状态切换。
            vm.ApplySummary(EmptySummary(model: "M-X"));
            Assert.Equal(Loc.T("QaEmptyActionClearModel", "Clear model filter"), vm.EmptyActionText);
            vm.ApplySummary(EmptySummary(model: null));
            Assert.Equal(Loc.T("QaEmptyActionWiden", "View last 30 days"), vm.EmptyActionText);
        });

    [Fact]
    public Task AlertStatusFilter_ReloadsListAndEmptyHint_WhileKeepingSummaryScope()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_p1_alertfilter_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                }

                var today = DateTime.Today;
                int resolvedId;
                await using (var db = await factory.CreateDbContextAsync())
                {
                    var open = StoredAlert("P1-OPEN", "M1", QualityAlertStatus.Open, today.AddHours(8), today.AddHours(9));
                    var resolved = StoredAlert("P1-RESOLVED", "M1", QualityAlertStatus.Resolved, today.AddHours(8), today.AddHours(9));
                    db.QualityAlerts.AddRange(open, resolved);
                    await db.SaveChangesAsync();
                    resolvedId = resolved.Id;
                }

                var service = new FakeStatsService();
                var repo = new OnlineTestRepository(factory);
                var alertService = new QualityAlertService(factory);
                using var vm = new QualityStatsViewModel(repo, service, alertService)
                {
                    FromDate = today,
                    ToDate = today
                };

                await vm.RefreshAsync();
                // 预警扫描在后台执行，不阻塞 RefreshAsync 返回。
                await WaitUntilAsync(() => vm.HasAlerts && vm.Alerts.Count == 2);
                Assert.Equal(4, vm.AlertStatusOptions.Count);
                Assert.True(vm.HasOpenAlert);

                // 按“已处置”筛选：列表只剩已处置记录，但角标/汇总仍统计当前范围全部状态。
                vm.SelectedAlertStatusFilter = vm.AlertStatusOptions.Single(x => x.Value == QualityAlertStatus.Resolved);
                await WaitUntilAsync(() => vm.Alerts.Count == 1 && vm.Alerts[0].Id == resolvedId);
                Assert.True(vm.HasOpenAlert);

                // 无匹配状态：列表为空并给出筛选空态说明。
                vm.SelectedAlertStatusFilter = vm.AlertStatusOptions.Single(x => x.Value == QualityAlertStatus.Acknowledged);
                await WaitUntilAsync(() => vm.Alerts.Count == 0 && !vm.HasAlerts);
                Assert.Equal(Loc.T("QaAlertNoneForFilter", "No alerts match the selected status filter."), vm.AlertEmptyHint);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task AlertListTruncation_ShowsNote_AndLimitsTo200()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            var vm = new QualityStatsViewModel(
                new OnlineTestRepository(new InMemoryDbFactory()),
                new QualityStatisticsService(new InMemoryDbFactory()));

            var alerts = Enumerable.Range(0, 200)
                .Select(i => new QualityAlert
                {
                    Id = i + 1,
                    AlertKey = $"K{i}",
                    Kind = QualityAlertKind.NgSpike,
                    Severity = QualityAlertSeverity.Warning,
                    Status = QualityAlertStatus.Open,
                    ModelName = "M1",
                    RuleKey = QualityAlertRules.NgRun,
                    DetectedAt = new DateTime(2026, 12, 4, 9, 0, 0),
                    WindowStart = new DateTime(2026, 12, 4, 8, 0, 0),
                    WindowEnd = new DateTime(2026, 12, 4, 9, 0, 0),
                    SampleCount = 3,
                    ViolationCount = 3
                })
                .ToList();

            vm.ApplyAlerts(alerts, new QualityAlertSummary(0, 200, 0, 250));
            Assert.Equal(200, vm.Alerts.Count);
            Assert.True(vm.HasAlertListNote);
            Assert.Contains("200", vm.AlertListNote, StringComparison.Ordinal);
        });

    [Fact]
    public Task QualityLabels_UnknownKeys_FallBackToLocalizedText()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;

            Assert.Equal(Loc.T("QaItemOther", "Other item"), QualityLabels.Item("FutureItemKey"));
            Assert.Equal(Loc.T("QaRuleOther", "Other rule"), QualityLabels.AlertRule("FutureRuleKey"));
            Assert.Equal(Loc.T("QaKindOther", "Other type"), QualityLabels.AlertKind((QualityAlertKind)999));
            Assert.Equal(Loc.T("QaItemFlow", "Air flow"), QualityLabels.Item(QualityStatisticsKeys.ItemFlow));
        });

    [Fact]
    public Task InsightsInvalidate_CancelsRunningAnalysis()
        => ui.RunAsync(async () =>
        {
            var service = new CancellationAwareInsightService();
            var vm = new QualityInsightsViewModel(service);
            var first = new QualityQuery(new DateTime(2026, 12, 1), new DateTime(2026, 12, 2), "A", null, QualityGroupBy.Day);
            var second = new QualityQuery(new DateTime(2026, 11, 1), new DateTime(2026, 11, 2), "B", null, QualityGroupBy.Day);

            vm.Invalidate(first);
            var firstLoad = vm.EnsureLoadedAsync();
            await service.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            vm.Invalidate(second);
            await service.FirstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.EnsureLoadedAsync();
            await firstLoad;

            Assert.True(service.FirstCancelled.Task.IsCompletedSuccessfully);
            Assert.Equal("100.0%", vm.FpyText);
            Assert.False(vm.IsBusy);
        });

    // ── 测试夹具 ───────────────────────────────────────────────────────────

    private static TestDbFactory CreateFactory(string tempDir)
        => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(tempDir, "qa.db")}")
            .Options);

    private static QualityAlert StoredAlert(
        string key, string model, QualityAlertStatus status, DateTime windowStart, DateTime windowEnd) => new()
    {
        AlertKey = key,
        Kind = QualityAlertKind.NgSpike,
        Severity = QualityAlertSeverity.Critical,
        Status = status,
        ModelName = model,
        RuleKey = QualityAlertRules.NgRun,
        DetectedAt = windowStart,
        LastSeenAt = windowEnd,
        WindowStart = windowStart,
        WindowEnd = windowEnd,
        SampleCount = 3,
        ViolationCount = 3
    };

    private static QualitySummary SampleSummary()
    {
        var start = new DateTime(2026, 12, 4, 8, 0, 0);
        return new QualitySummary(
            From: start,
            To: start,
            ModelName: null,
            LineNum: null,
            GroupBy: QualityGroupBy.Day,
            Total: 100,
            Ok: 95,
            Ng: 5,
            NgOccurrences: 5,
            NgWithoutReason: 0,
            TrendDeltaPoints: 0,
            ShiftStartHour: 8,
            ShiftLengthHours: 12,
            Buckets: Array.Empty<QualityBucket>(),
            NgReasons: new[] { new NgReasonItem(QualityStatisticsKeys.ItemFlow, 5, 100.0, 100.0) },
            Capability: Array.Empty<CapabilityRow>(),
            Takt: new TaktStats(0, 0, 0, 0, 0, 0, 0));
    }

    private static QualitySummary EmptySummary(string? model) => new(
        From: new DateTime(2026, 12, 4),
        To: new DateTime(2026, 12, 4),
        ModelName: model,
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
        Takt: new TaktStats(0, 0, 0, 0, 0, 0, 0));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met within the timeout.");
            await Task.Delay(20);
        }
    }

    private sealed class InMemoryDbFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options;

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class FakeStatsService : QualityStatisticsService
    {
        private int _overviewCalls;
        public FakeStatsService() : base(null!) { }

        public int OverviewCalls => Volatile.Read(ref _overviewCalls);
        public Func<QualityQuery, Task<QualityTrendData>>? TrendHandler { get; set; }
        public Func<QualityQuery, Task<QualityNgAnalysis>>? NgHandler { get; set; }
        public Func<QualityQuery, Task<QualityComparisonSummary>>? ComparisonHandler { get; set; }

        public override Task<QualityOverview> GetQualityOverviewAsync(
            QualityQuery query,
            int shiftStartHour = DefaultShiftStartHour,
            int shiftLengthHours = DefaultShiftLengthHours,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _overviewCalls);
            return Task.FromResult(new QualityOverview(
                query.RangeStart,
                query.RangeEndExclusive.AddDays(-1),
                string.IsNullOrWhiteSpace(query.ModelName) ? null : query.ModelName,
                query.LineNum,
                query.GroupBy,
                query.Standard,
                shiftStartHour,
                shiftLengthHours,
                10, 9, 1));
        }

        public override Task<QualityTrendData> GetQualityTrendAsync(
            QualityQuery query,
            int shiftStartHour = DefaultShiftStartHour,
            int shiftLengthHours = DefaultShiftLengthHours,
            CancellationToken ct = default)
            => TrendHandler?.Invoke(query)
               ?? Task.FromResult(new QualityTrendData(Array.Empty<QualityBucket>(), 0, 10, 9, 1));

        public override Task<QualityNgAnalysis> GetNgAnalysisAsync(
            QualityQuery query,
            double idleThresholdSeconds = DefaultIdleThresholdSeconds,
            CancellationToken ct = default)
            => NgHandler?.Invoke(query)
               ?? Task.FromResult(new QualityNgAnalysis(
                   Array.Empty<NgReasonItem>(), 0, 0, new TaktStats(0, 0, 0, 0, 0, 0, 0)));

        public override Task<QualityDataHealth> GetDataHealthAsync(
            QualityQuery query,
            CancellationToken ct = default)
            => Task.FromResult(QualityDataHealth.Empty);

        public override Task<IReadOnlyList<CapabilityRow>> GetCapabilityAsync(
            QualityQuery query,
            CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CapabilityRow>>(Array.Empty<CapabilityRow>());

        public override Task<QualityComparisonSummary> GetComparisonAsync(
            QualityQuery query,
            double idleThresholdSeconds = DefaultIdleThresholdSeconds,
            CancellationToken ct = default)
            => ComparisonHandler?.Invoke(query) ?? Task.FromResult(QualityComparisonSummary.Empty);
    }

    private sealed class CancellationAwareInsightService : QualityInsightService
    {
        public CancellationAwareInsightService() : base(null!) { }

        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<QualityInsightSummary> BuildAsync(
            QualityQuery query,
            CancellationToken ct = default)
        {
            if (query.ModelName == "A")
            {
                using var registration = ct.Register(() => FirstCancelled.TrySetResult());
                FirstStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            var firstPass = new FirstPassStats(1, 1, 1, 0, 0, 0, 100, 100, 0, true, 0);
            return new QualityInsightSummary(
                query.From,
                query.To,
                query.ModelName,
                1,
                0,
                0,
                false,
                firstPass,
                Array.Empty<RetestRow>(),
                Array.Empty<EnvironmentCorrelationRow>(),
                Array.Empty<CalibrationComparisonRow>(),
                Array.Empty<MarginRow>());
        }
    }
}
