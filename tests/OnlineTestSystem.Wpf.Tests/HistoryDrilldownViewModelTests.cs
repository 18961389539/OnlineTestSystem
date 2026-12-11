using System.IO;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public sealed class HistoryDrilldownViewModelTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public HistoryDrilldownViewModelTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_history_drill_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "history.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    [Fact]
    public Task ApplyQualityDrilldown_KeepsExactWindowAndCanReturnToRegularQuery()
        => _ui.RunAsync(async () =>
        {
            var start = new DateTime(2026, 12, 8, 9, 0, 0);
            string snapshot;
            await using (var db = await _factory.CreateDbContextAsync())
            {
                var model = new VacuumModelSetting
                {
                    ModelName = "HISTORY-DRILL",
                    LineNum = 1,
                    EnableOpenTest = true,
                    QLo = 40,
                    QHi = 60,
                    OpenPowerLo = 0,
                    OpenPowerHi = 800,
                    OpenCurLo = 0,
                    OpenCurHi = 10
                };
                db.VacuumSettings.Add(model);
                await db.SaveChangesAsync();
                snapshot = SpecSnapshot.From(
                    model,
                    new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

                db.TestRecords.AddRange(
                    Record("BEFORE", 1, start.AddMinutes(-1), 70, 400),
                    Record("FLOW-NG", 1, start, 70, 400),
                    Record("POWER-NG", 1, start.AddMinutes(5), 50, 900),
                    Record("AT-END", 1, start.AddHours(1), 70, 400),
                    Record("LINE2", 2, start.AddMinutes(10), 70, 400));
                await db.SaveChangesAsync();
            }

            var repo = new OnlineTestRepository(_factory);
            var vm = new HistoryQueryViewModel(repo, new ExcelReportExporter());
            await vm.ApplyQualityDrilldownAsync(new QualityDrilldownRequest(
                Source: QualityDrilldownSource.NgReason,
                FromInclusive: start,
                ToExclusive: start.AddHours(1),
                ModelName: "HISTORY-DRILL",
                LineNum: 1,
                Result: "NG",
                ItemKey: QualityStatisticsKeys.ItemFlow,
                ItemMustBeNg: true));

            var row = Assert.Single(vm.Records);
            Assert.Equal("FLOW-NG", row.RecId);
            Assert.True(vm.HasQualityDrilldown);
            Assert.True(vm.IsNgOnlyLocked);
            Assert.True(vm.FilterNgOnly);
            Assert.Contains("HISTORY-DRILL", vm.QualityDrilldownText);
            Assert.Equal(start.Date, vm.FromDate);
            Assert.Equal(start.Date, vm.ToDate);

            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.Single(vm.Records);

            await vm.ClearQualityDrilldownCommand.ExecuteAsync(null);
            Assert.False(vm.HasQualityDrilldown);
            Assert.False(vm.IsNgOnlyLocked);
            Assert.Equal(5, vm.TotalRecordCount);
            Assert.All(vm.Records, record => Assert.Equal("NG", record.TestValue));

            TestRecord Record(
                string id,
                int line,
                DateTime time,
                double q,
                double power) => new()
            {
                RecId = id,
                Sn = $"SN-{id}",
                ModelName = "HISTORY-DRILL",
                LineNum = line,
                AddTime = time,
                TestValue = "NG",
                TestQ = q,
                TestOpenPower = power,
                TestOpenCurrent = 2,
                SpecSnapshotJson = snapshot
            };
        });

    [Theory]
    [InlineData(815, 93, "89.8%")]
    [InlineData(2, 1, "66.7%")]
    [InlineData(1, 0, "100.0%")]
    [InlineData(0, 0, "—")]
    public Task HistoryTrendChart_RateUsesOneDecimalPlace(int ok, int ng, string expected)
        => _ui.RunAsync(() =>
        {
            var chart = new HistoryTrendChart { OkCount = ok, NgCount = ng };
            var label = (TextBlock)chart.FindName("TxtRate")!;
            Assert.Equal(expected, label.Text);
            return Task.CompletedTask;
        });

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options)
        : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
