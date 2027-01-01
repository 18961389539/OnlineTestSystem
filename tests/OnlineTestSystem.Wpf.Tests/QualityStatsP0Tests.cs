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
/// 质量页 P0 修复回归：
/// · 能力/对比不再取决于是否访问过页签（导出与结论口径一致）；
/// · 目标 Cpk 参与能力判级、越界拉回并持久化；
/// · 重新进入页面保留机型筛选且只刷新一次；
/// · 预警切换清空处置说明、旧图表结果不覆盖新选中项、语言切换不重查图表；
/// · 预警概览按当前筛选范围统计（与列表同口径）。
/// </summary>
[Collection(WpfCollection.Name)]
public class QualityStatsP0Tests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Export_WithoutOpeningTabs_IncludesCapabilityAndComparison()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_p0_export_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                }
                var start = new DateTime(2026, 12, 4, 9, 0, 0);
                await SeedCapabilityRecordsAsync(factory, "EXPORT-M", start);

                var service = new TrackingQualityStatisticsService(factory);
                var repo = new OnlineTestRepository(factory);
                using var vm = new QualityStatsViewModel(repo, service)
                {
                    FromDate = start.Date,
                    ToDate = start.Date,
                    SelectedModel = new QualityOption<string>("EXPORT-M", "EXPORT-M")
                };

                await vm.RefreshAsync();
                Assert.Equal(0, vm.SelectedTabIndex);

                string exportDir = Path.Combine(AppContext.BaseDirectory, "Exports", "Quality");
                Directory.CreateDirectory(exportDir);
                var before = Directory.GetFiles(exportDir, "Quality_*.csv")
                    .ToDictionary(p => p, File.GetLastWriteTimeUtc, StringComparer.OrdinalIgnoreCase);
                DateTime testStart = DateTime.UtcNow.AddSeconds(-2);

                await vm.ExportCsvCommand.ExecuteAsync(null);

                string created = Directory.GetFiles(exportDir, "Quality_*.csv")
                    .Where(p => !before.ContainsKey(p) || File.GetLastWriteTimeUtc(p) >= testStart)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .First();
                try
                {
                    string csv = await File.ReadAllTextAsync(created);
                    // 没有点过“过程能力”页签，也没有点过“查询对比”，导出仍应补齐两层数据。
                    Assert.True(service.CapabilityCalls >= 1);
                    Assert.Equal(1, service.ComparisonCalls);
                    Assert.True(vm.HasComparisons);
                    Assert.Contains(csv.Split('\n'), line =>
                        line.StartsWith("EXPORT-M,", StringComparison.Ordinal) && line.Contains(",40,60,", StringComparison.Ordinal));
                    Assert.Contains("Cpk", csv, StringComparison.Ordinal);
                }
                finally
                {
                    try { File.Delete(created); } catch { }
                }
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task Activate_PreservesSelectedModel_AndRefreshesOnce()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_p0_activate_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                    db.VacuumSettings.AddRange(
                        new VacuumModelSetting { ModelName = "P0-MA" },
                        new VacuumModelSetting { ModelName = "P0-MB" });
                    await db.SaveChangesAsync();
                }

                var service = new TrackingQualityStatisticsService(factory);
                var repo = new OnlineTestRepository(factory);
                using var vm = new QualityStatsViewModel(repo, service);

                await vm.ActivateAsync();
                int optionCount = vm.ModelOptions.Count;
                Assert.True(optionCount >= 3);
                Assert.Contains(vm.ModelOptions, x => x.Value == "P0-MA");
                Assert.Contains(vm.ModelOptions, x => x.Value == "P0-MB");
                await WaitUntilAsync(() => !vm.IsBusy);

                int callsBeforeSelect = service.OverviewCalls;
                vm.SelectedModel = vm.ModelOptions.Single(x => x.Value == "P0-MB");
                // 筛选变更有 300ms 防抖窗口：等到该次刷新真正完成再记录基线。
                await WaitUntilAsync(() => service.OverviewCalls >= callsBeforeSelect + 1 && !vm.IsBusy);
                int callsBeforeReenter = service.OverviewCalls;
                Assert.Equal(callsBeforeSelect + 1, callsBeforeReenter);

                // 再次进入质量页：保留 P0-MB，且只刷新一次（旧实现会重置成全部机型并触发两次查询）。
                await vm.ActivateAsync();

                Assert.Equal("P0-MB", vm.SelectedModel?.Value);
                Assert.Equal(optionCount, vm.ModelOptions.Count);
                Assert.Equal(callsBeforeReenter + 1, service.OverviewCalls);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task TargetCpk_DrivesCapabilityStatus_ClampsAndPersists()
        => ui.RunAsync(async () =>
        {
            await Task.CompletedTask;
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_p0_targets_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var store = new QualityTargetStore(Path.Combine(tempDir, "QualityTargets.json"));
                var factory = new InMemoryDbFactory();
                var repo = new OnlineTestRepository(factory);
                var service = new QualityStatisticsService(factory);

                using var vm = new QualityStatsViewModel(repo, service, alertService: null, targetStore: store);
                vm.ApplySummary(SampleSummary());

                // 默认目标 1.33：Cpk 1.45 能力充足，Cpk 0.72 能力不足。
                Assert.True(vm.Capability[1].IsCapable);
                Assert.True(vm.Capability[0].IsInsufficient);

                // 目标提到 1.50：1.45 不再算充足，但仍高于 1.00 → 临界/关注。
                vm.TargetCpk = 1.5;
                Assert.False(vm.Capability[1].IsCapable);
                Assert.True(vm.Capability[1].IsMarginal);
                Assert.False(vm.Capability[1].IsInsufficient);

                // 越界输入被拉回合法区间。
                vm.TargetCpk = 0.2;
                Assert.Equal(QualityStatsViewModel.MinTargetCpk, vm.TargetCpk);
                vm.TargetCpk = 9;
                Assert.Equal(QualityStatsViewModel.MaxTargetCpk, vm.TargetCpk);
                vm.TargetYield = 150;
                Assert.Equal(100, vm.TargetYield);

                vm.TargetCpk = 1.6;
                vm.TargetYield = 98.5;

                var restored = store.Read();
                Assert.NotNull(restored);
                Assert.Equal(1.6, restored!.TargetCpk);
                Assert.Equal(98.5, restored.TargetYield);

                using var reloaded = new QualityStatsViewModel(repo, service, alertService: null, targetStore: store);
                Assert.Equal(1.6, reloaded.TargetCpk);
                Assert.Equal(98.5, reloaded.TargetYield);
                Assert.Contains("1.6", reloaded.CapabilityLegendText, StringComparison.Ordinal);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task AlertSelection_ResetsDisposition_AndLanguageSwitchDoesNotReloadChart()
        => ui.RunAsync(async () =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);
            var alertService = new SpyAlertService(factory);
            using var vm = new QualityStatsViewModel(repo, service, alertService);

            var alerts = new[]
            {
                Alert(1, "M1", QualityStatisticsKeys.ItemFlow),
                Alert(2, "M1", QualityStatisticsKeys.ItemPower)
            };
            vm.ApplyAlerts(alerts, new QualityAlertSummary(2, 0, 0, 2));
            await WaitUntilAsync(() => alertService.ChartCalls == 1);
            Assert.Equal(1, vm.SelectedAlert?.Id);
            Assert.True(vm.SelectedAlert!.HasDisposition);
            Assert.True(vm.SelectedAlert.HasHandledText);
            Assert.Contains("alice", vm.SelectedAlert.HandledText, StringComparison.Ordinal);

            vm.DispositionText = "note for first";
            vm.SelectedAlert = vm.Alerts[1];
            Assert.Equal(string.Empty, vm.DispositionText);
            await WaitUntilAsync(() => alertService.ChartCalls == 2);
            Assert.Equal(2, vm.SelectedAlert?.Id);

            vm.DispositionText = "typed note";
            int callsBeforeLanguageSwitch = alertService.ChartCalls;
            try
            {
                App.ApplyLanguage("en-US", persist: false);

                // 语言切换只重算文案：不重新查图表、不清空正在填写的处置说明、保留选中项。
                Assert.Equal(callsBeforeLanguageSwitch, alertService.ChartCalls);
                Assert.Equal("typed note", vm.DispositionText);
                Assert.Equal(2, vm.SelectedAlert?.Id);
                Assert.True(vm.HasAlerts);
            }
            finally
            {
                App.ApplyLanguage("zh-CN", persist: false);
            }
        });

    [Fact]
    public Task AlertChart_StaleResponseDoesNotOverrideNewSelection()
        => ui.RunAsync(async () =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var service = new QualityStatisticsService(factory);
            var alertService = new GatedAlertService(factory);
            using var vm = new QualityStatsViewModel(repo, service, alertService);

            var alerts = new[]
            {
                Alert(1, "SLOW", QualityStatisticsKeys.ItemFlow),
                Alert(2, "FAST", QualityStatisticsKeys.ItemPower)
            };
            vm.ApplyAlerts(alerts, new QualityAlertSummary(2, 0, 0, 2));
            await WaitUntilAsync(() => alertService.Pending.Count == 1);

            vm.SelectedAlert = vm.Alerts[1];
            await WaitUntilAsync(() => alertService.Pending.Count == 2);

            var fastChart = BuildChart("FAST", center: 2);
            alertService.Pending[1].SetResult(fastChart);
            await WaitUntilAsync(() => ReferenceEquals(vm.AlertChart, fastChart));

            // 旧选中项的查询晚到：不得覆盖当前图表与标题。
            alertService.Pending[0].SetResult(BuildChart("SLOW", center: 1));
            await Task.Delay(60);

            Assert.Same(fastChart, vm.AlertChart);
            Assert.Contains("FAST", vm.AlertChartTitle, StringComparison.Ordinal);
        });

    [Fact]
    public Task AlertSummary_IsScopedToQueryRangeAndModel()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_p0_alertsum_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                }

                var day = new DateTime(2026, 12, 4);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    db.QualityAlerts.AddRange(
                        StoredAlert("A1", "M1", QualityAlertSeverity.Critical, QualityAlertStatus.Open,
                            day.AddHours(8), day.AddHours(9)),
                        StoredAlert("A2", "M2", QualityAlertSeverity.Warning, QualityAlertStatus.Open,
                            day.AddHours(8), day.AddHours(9)),
                        StoredAlert("A3", "M1", QualityAlertSeverity.Critical, QualityAlertStatus.Resolved,
                            day.AddHours(8), day.AddHours(9)),
                        StoredAlert("A4", "M1", QualityAlertSeverity.Critical, QualityAlertStatus.Open,
                            day.AddDays(-5), day.AddDays(-5).AddHours(1)));
                    await db.SaveChangesAsync();
                }

                var service = new QualityAlertService(factory);
                var scoped = await service.GetSummaryAsync(new QualityAlertQuery(From: day, To: day, ModelName: "M1"));

                Assert.Equal(1, scoped.OpenCritical);
                Assert.Equal(0, scoped.OpenWarning);
                Assert.Equal(2, scoped.Total);

                // 全局口径仍保留（不限机型/时间）。
                var global = await service.GetSummaryAsync();
                Assert.Equal(2, global.OpenCritical);
                Assert.Equal(1, global.OpenWarning);
                Assert.Equal(4, global.Total);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    // ── 测试夹具 ───────────────────────────────────────────────────────────

    private static TestDbFactory CreateFactory(string tempDir)
        => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(tempDir, "qa.db")}")
            .Options);

    private static string SnapshotJson(string model) => SpecSnapshot.From(
        new VacuumModelSetting
        {
            ModelName = model,
            QLo = 40,
            QHi = 60,
            OpenPowerLo = 0,
            OpenPowerHi = 800,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            EnableOpenTest = true,
            EnableVacTest = true
        },
        new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

    private static async Task SeedCapabilityRecordsAsync(TestDbFactory factory, string model, DateTime start)
    {
        await using var db = await factory.CreateDbContextAsync();
        var rows = new List<TestRecord>();
        for (int i = 0; i < 31; i++)
        {
            string id = $"E{i:D3}";
            rows.Add(new TestRecord
            {
                RecId = id,
                Sn = "SN-" + id,
                ModelName = model,
                LineNum = 1,
                AddTime = start.AddMinutes(i),
                Unit = "L/s",
                Standard = "CN",
                TestQ = 48 + i % 5,
                TestOpenPower = 400,
                TestOpenCurrent = 2,
                TestVacuum = 10 + i % 5,
                TestValue = "OK",
                SpecSnapshotJson = SnapshotJson(model)
            });
        }
        db.TestRecords.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static QualityAlert Alert(int id, string model, string itemKey) => new()
    {
        Id = id,
        AlertKey = $"BeyondLimits|{model}|{itemKey}",
        Kind = QualityAlertKind.BeyondLimits,
        Severity = QualityAlertSeverity.Critical,
        Status = QualityAlertStatus.Open,
        ModelName = model,
        ItemKey = itemKey,
        Unit = "L/s",
        RuleKey = QualityAlertRules.BeyondLimits,
        DetectedAt = new DateTime(2026, 12, 4, 9, 0, 0),
        LastSeenAt = new DateTime(2026, 12, 4, 9, 0, 0),
        WindowStart = new DateTime(2026, 12, 4, 8, 0, 0),
        WindowEnd = new DateTime(2026, 12, 4, 9, 0, 0),
        SampleCount = 20,
        ViolationCount = 1,
        CenterLine = 50,
        Ucl = 51,
        Lcl = 49,
        Value = 55,
        AcknowledgedBy = "alice",
        AcknowledgedAt = new DateTime(2026, 12, 4, 10, 0, 0),
        Disposition = "existing note"
    };

    private static QualityAlert StoredAlert(
        string key, string model, QualityAlertSeverity severity, QualityAlertStatus status,
        DateTime windowStart, DateTime windowEnd) => new()
    {
        AlertKey = key,
        Kind = QualityAlertKind.BeyondLimits,
        Severity = severity,
        Status = status,
        ModelName = model,
        ItemKey = QualityStatisticsKeys.ItemFlow,
        RuleKey = QualityAlertRules.BeyondLimits,
        DetectedAt = windowStart,
        LastSeenAt = windowEnd,
        WindowStart = windowStart,
        WindowEnd = windowEnd,
        SampleCount = 20,
        ViolationCount = 1
    };

    private static SpcChart BuildChart(string model, double center) => new(
        ModelName: model,
        ItemKey: QualityStatisticsKeys.ItemFlow,
        Unit: "L/s",
        SampleCount: 20,
        CenterLine: center,
        Sigma: 1,
        Ucl: center + 3,
        Lcl: center - 3,
        MrBar: 1,
        MrUcl: 4,
        Points: new[] { new SpcPoint(0, new DateTime(2026, 12, 4, 9, 0, 0), center, false, string.Empty) });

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
            Ok: 90,
            Ng: 10,
            NgOccurrences: 10,
            NgWithoutReason: 0,
            TrendDeltaPoints: 0,
            ShiftStartHour: 8,
            ShiftLengthHours: 12,
            Buckets: new[] { new QualityBucket("202612040800", "12-04", start, start.AddDays(1), 100, 90, 10) },
            NgReasons: new[] { new NgReasonItem(QualityStatisticsKeys.ItemFlow, 10, 100.0, 100.0) },
            Capability: new[]
            {
                Capability(QualityStatisticsKeys.ItemVacuum, cpk: 0.72),
                Capability(QualityStatisticsKeys.ItemFlow, cpk: 1.45)
            },
            Takt: new TaktStats(10, 30, 30, 30, 0, 0, 120));
    }

    private static CapabilityRow Capability(string key, double cpk) => new(
        ModelName: "C3003-B3",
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

    /// <summary>页面冒烟/映射测试不落库：工厂只用于构造服务，不打开连接。</summary>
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

    private sealed class TrackingQualityStatisticsService(IDbContextFactory<AppDbContext> factory)
        : QualityStatisticsService(factory)
    {
        private int _overviewCalls;
        private int _capabilityCalls;
        private int _comparisonCalls;

        public int OverviewCalls => Volatile.Read(ref _overviewCalls);
        public int CapabilityCalls => Volatile.Read(ref _capabilityCalls);
        public int ComparisonCalls => Volatile.Read(ref _comparisonCalls);

        public override async Task<QualityOverview> GetQualityOverviewAsync(
            QualityQuery query,
            int shiftStartHour = DefaultShiftStartHour,
            int shiftLengthHours = DefaultShiftLengthHours,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _overviewCalls);
            return await base.GetQualityOverviewAsync(query, shiftStartHour, shiftLengthHours, ct);
        }

        public override async Task<IReadOnlyList<CapabilityRow>> GetCapabilityAsync(
            QualityQuery query,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _capabilityCalls);
            return await base.GetCapabilityAsync(query, ct);
        }

        public override async Task<QualityComparisonSummary> GetComparisonAsync(
            QualityQuery query,
            double idleThresholdSeconds = DefaultIdleThresholdSeconds,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _comparisonCalls);
            return await base.GetComparisonAsync(query, idleThresholdSeconds, ct);
        }
    }

    private class SpyAlertService(IDbContextFactory<AppDbContext> factory) : QualityAlertService(factory)
    {
        private int _chartCalls;
        public int ChartCalls => Volatile.Read(ref _chartCalls);

        public override Task<SpcChart?> BuildChartAsync(
            string modelName,
            string itemKey,
            DateTime from,
            DateTime to,
            AlertRuleSettings? settings = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _chartCalls);
            return Task.FromResult<SpcChart?>(BuildChart(modelName, center: 50));
        }
    }

    private sealed class GatedAlertService(IDbContextFactory<AppDbContext> factory) : QualityAlertService(factory)
    {
        public List<TaskCompletionSource<SpcChart?>> Pending { get; } = new();

        public override Task<SpcChart?> BuildChartAsync(
            string modelName,
            string itemKey,
            DateTime from,
            DateTime to,
            AlertRuleSettings? settings = null,
            CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<SpcChart?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending.Add(tcs);
            return tcs.Task;
        }
    }
}
