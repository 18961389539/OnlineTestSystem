using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class QualityStatsLayeredViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Refresh_LoadsBaseLayers_PreloadsCapabilityInBackground_AndKeepsComparisonLazy()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_vm_layer_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                }
                var start = new DateTime(2026, 12, 4, 8, 0, 0);
                await SeedAsync(factory, start);

                var service = new TrackingQualityStatisticsService(factory);
                var repo = new OnlineTestRepository(factory);
                using var vm = new QualityStatsViewModel(repo, service)
                {
                    FromDate = start.Date,
                    ToDate = start.Date,
                    SelectedModel = new QualityOption<string>("LAYER-BIG", "LAYER-BIG")
                };

                await vm.RefreshAsync();

                Assert.Equal(1, service.OverviewCalls);
                Assert.Equal(1, service.TrendCalls);
                Assert.Equal(1, service.NgCalls);
                Assert.Equal(1, service.HealthCalls);
                Assert.Equal(0, service.ComparisonCalls);

                Assert.Equal("31", vm.TotalText);
                Assert.True(vm.HasData);
                Assert.NotEmpty(vm.Buckets);
                Assert.NotEmpty(vm.NgReasons);
                Assert.NotEmpty(vm.NgSummaryText);
                Assert.Contains("1", vm.NgSummaryText);
                Assert.False(vm.HasComparisons);

                // 过程能力在基础层之后后台预取：结论卡/导出不再取决于是否打开过程能力页签。
                await WaitUntilAsync(() => service.CapabilityCalls == 1 && vm.Capability.Count > 0);
                Assert.NotEmpty(vm.Capability);

                // 打开过程能力页签复用同一结果，不重复查库。
                vm.SelectedTabIndex = 2;
                await Task.Delay(60);
                Assert.Equal(1, service.CapabilityCalls);
                Assert.NotEmpty(vm.Capability);
                Assert.Equal(0, service.ComparisonCalls);

                // 周期对比只在主动查询时计算。
                await vm.LoadComparisonCommand.ExecuteAsync(null);
                Assert.Equal(1, service.ComparisonCalls);
                Assert.True(vm.HasComparisons);
                Assert.Equal(3, vm.Comparisons.Count);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    [Fact]
    public Task Refresh_WhenQueryChanges_OldResultCannotOverrideNewResult()
        => ui.RunAsync(async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"ots_qa_vm_race_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var factory = CreateFactory(tempDir);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    await DatabaseInitializer.InitializeAsync(db);
                }
                var start = new DateTime(2026, 12, 4, 8, 0, 0);
                await using (var db = await factory.CreateDbContextAsync())
                {
                    db.TestRecords.AddRange(
                        Record("O1", "OLD", start, true),
                        Record("O2", "OLD", start.AddMinutes(1), false),
                        Record("N1", "NEW", start, true));
                    await db.SaveChangesAsync();
                }

                var service = new GatedOverviewService(factory);
                var repo = new OnlineTestRepository(factory);
                using var vm = new QualityStatsViewModel(repo, service)
                {
                    FromDate = start.Date,
                    ToDate = start.Date,
                    SelectedModel = new QualityOption<string>("OLD", "OLD")
                };

                var oldRefresh = vm.RefreshAsync();
                await service.OldEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(oldRefresh.IsCompleted);

                // 切换条件并启动新查询：新查询应取消旧查询并先落地。
                vm.SelectedModel = new QualityOption<string>("NEW", "NEW");
                await vm.RefreshAsync();
                Assert.Equal("1", vm.TotalText);
                Assert.Equal(new DateTime(2026, 12, 4), vm.FromDate);

                // 旧查询现在才返回 2 条记录：不得覆盖新查询结果。
                service.ReleaseOld.TrySetResult(true);
                await oldRefresh;
                Assert.Equal("1", vm.TotalText);
                Assert.Equal("100.0%", vm.YieldText);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

    private static TestDbFactory CreateFactory(string tempDir)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(tempDir, "qa.db")}")
            .Options;
        return new TestDbFactory(options);
    }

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

    private static TestRecord Record(string recId, string model, DateTime time, bool ok) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = model,
        LineNum = 1,
        AddTime = time,
        Unit = "L/s",
        Standard = "CN",
        TestQ = ok ? 50 : 150,
        TestOpenPower = 400,
        TestOpenCurrent = 2,
        TestVacuum = 10,
        TestValue = ok ? "OK" : "NG",
        SpecSnapshotJson = SnapshotJson(model)
    };

    private static async Task SeedAsync(TestDbFactory factory, DateTime start)
    {
        await using var db = await factory.CreateDbContextAsync();
        var rows = new List<TestRecord>();
        for (int i = 0; i < 31; i++)
        {
            string id = $"L{i:D3}";
            rows.Add(Record(id, "LAYER-BIG", start.AddMinutes(i), ok: i != 0));
        }
        db.TestRecords.AddRange(rows);
        await db.SaveChangesAsync();
    }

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

    private sealed class TrackingQualityStatisticsService(IDbContextFactory<AppDbContext> factory)
        : QualityStatisticsService(factory)
    {
        public int OverviewCalls { get; private set; }
        public int TrendCalls { get; private set; }
        public int NgCalls { get; private set; }
        public int HealthCalls { get; private set; }
        public int CapabilityCalls { get; private set; }
        public int ComparisonCalls { get; private set; }

        public override async Task<QualityOverview> GetQualityOverviewAsync(
            QualityQuery query,
            int shiftStartHour = DefaultShiftStartHour,
            int shiftLengthHours = DefaultShiftLengthHours,
            CancellationToken ct = default)
        {
            OverviewCalls++;
            return await base.GetQualityOverviewAsync(query, shiftStartHour, shiftLengthHours, ct);
        }

        public override async Task<QualityTrendData> GetQualityTrendAsync(
            QualityQuery query,
            int shiftStartHour = DefaultShiftStartHour,
            int shiftLengthHours = DefaultShiftLengthHours,
            CancellationToken ct = default)
        {
            TrendCalls++;
            return await base.GetQualityTrendAsync(query, shiftStartHour, shiftLengthHours, ct);
        }

        public override async Task<QualityNgAnalysis> GetNgAnalysisAsync(
            QualityQuery query,
            double idleThresholdSeconds = DefaultIdleThresholdSeconds,
            CancellationToken ct = default)
        {
            NgCalls++;
            return await base.GetNgAnalysisAsync(query, idleThresholdSeconds, ct);
        }

        public override async Task<QualityDataHealth> GetDataHealthAsync(
            QualityQuery query,
            CancellationToken ct = default)
        {
            HealthCalls++;
            return await base.GetDataHealthAsync(query, ct);
        }

        public override async Task<IReadOnlyList<CapabilityRow>> GetCapabilityAsync(
            QualityQuery query,
            CancellationToken ct = default)
        {
            CapabilityCalls++;
            return await base.GetCapabilityAsync(query, ct);
        }

        public override async Task<QualityComparisonSummary> GetComparisonAsync(
            QualityQuery query,
            double idleThresholdSeconds = DefaultIdleThresholdSeconds,
            CancellationToken ct = default)
        {
            ComparisonCalls++;
            return await base.GetComparisonAsync(query, idleThresholdSeconds, ct);
        }
    }

    private sealed class GatedOverviewService(IDbContextFactory<AppDbContext> factory)
        : QualityStatisticsService(factory)
    {
        private int _overviewCalls;
        public int OverviewCalls => Volatile.Read(ref _overviewCalls);
        public TaskCompletionSource<bool> OldEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseOld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<QualityOverview> GetQualityOverviewAsync(
            QualityQuery query,
            int shiftStartHour = DefaultShiftStartHour,
            int shiftLengthHours = DefaultShiftLengthHours,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _overviewCalls);
            if (string.Equals(query.ModelName, "OLD", StringComparison.Ordinal))
            {
                OldEntered.TrySetResult(true);
                await ReleaseOld.Task;
                return await base.GetQualityOverviewAsync(
                    query, shiftStartHour, shiftLengthHours, CancellationToken.None);
            }
            return await base.GetQualityOverviewAsync(query, shiftStartHour, shiftLengthHours, ct);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
