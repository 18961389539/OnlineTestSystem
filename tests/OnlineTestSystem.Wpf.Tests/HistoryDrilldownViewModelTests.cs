using System.IO;
using System.Windows.Controls;
using ClosedXML.Excel;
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

    /// <summary>历史查询：仅选择标准筛选也能执行查询，并按记录冻结标准过滤。</summary>
    [Fact]
    public Task Query_FiltersByStandard_WithoutKeywordOrTimeRange()
        => _ui.RunAsync(async () =>
        {
            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "H-CN", Sn = "S1", ModelName = "STD-HIST", LineNum = 1, Standard = "CN", TestValue = "OK", AddTime = DateTime.Now },
                    new TestRecord { RecId = "H-EU", Sn = "S2", ModelName = "STD-HIST", LineNum = 1, Standard = "EU", TestValue = "OK", AddTime = DateTime.Now },
                    new TestRecord { RecId = "H-US", Sn = "S3", ModelName = "STD-HIST", LineNum = 1, Standard = "US", TestValue = "OK", AddTime = DateTime.Now });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(_factory), new ExcelReportExporter());
            vm.StandardFilterIndex = 3; // US
            await vm.QueryCommand.ExecuteAsync(null);

            var row = Assert.Single(vm.Records);
            Assert.Equal("H-US", row.RecId);
        });

    /// <summary>质量统计下钻携带标准筛选：历史页同步标准下拉、查询条件与下钻说明。</summary>
    [Fact]
    public Task ApplyQualityDrilldown_CarriesStandardFilter()
        => _ui.RunAsync(async () =>
        {
            var start = new DateTime(2026, 12, 8, 9, 0, 0);
            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "D-CN", Sn = "S1", ModelName = "STD-DRILL", LineNum = 1, Standard = "CN", TestValue = "OK", AddTime = start.AddMinutes(1) },
                    new TestRecord { RecId = "D-US", Sn = "S2", ModelName = "STD-DRILL", LineNum = 1, Standard = "US", TestValue = "OK", AddTime = start.AddMinutes(2) });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(_factory), new ExcelReportExporter());
            await vm.ApplyQualityDrilldownAsync(new QualityDrilldownRequest(
                Source: QualityDrilldownSource.Bucket,
                FromInclusive: start,
                ToExclusive: start.AddHours(1),
                ModelName: "STD-DRILL",
                LineNum: 1,
                Standard: "US"));

            Assert.Equal(3, vm.StandardFilterIndex);
            var row = Assert.Single(vm.Records);
            Assert.Equal("D-US", row.RecId);
            Assert.Contains("US", vm.QualityDrilldownText);
        });

    /// <summary>质量统计页选择标准后，刷新查询按标准过滤并回显当前标准。</summary>
    [Fact]
    public Task QualityStats_StandardFilter_QueriesOnlySelectedStandard()
        => _ui.RunAsync(async () =>
        {
            var day = new DateTime(2026, 12, 8, 9, 0, 0);
            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.AddRange(
                    new TestRecord { RecId = "Q-CN", Sn = "S1", ModelName = "STD-QA", LineNum = 1, Standard = "CN", TestValue = "OK", AddTime = day },
                    new TestRecord { RecId = "Q-US", Sn = "S2", ModelName = "STD-QA", LineNum = 1, Standard = "US", TestValue = "OK", AddTime = day.AddMinutes(1) });
                await db.SaveChangesAsync();
            }

            var repo = new OnlineTestRepository(_factory);
            using var vm = new QualityStatsViewModel(repo, new QualityStatisticsService(_factory))
            {
                FromDate = day.Date,
                ToDate = day.Date
            };
            Assert.Equal(4, vm.StandardOptions.Count);

            vm.SelectedStandard = vm.StandardOptions.First(x => x.Value == "US");
            await vm.RefreshAsync();

            Assert.Equal("US", vm.SelectedStandard?.Value);
            Assert.Equal("1", vm.TotalText);
        });

    /// <summary>历史导出：美标记录应自动路由到 ASTM 模板（CFM / inH₂O / Air Watts）。</summary>
    [Fact]
    public Task ExportToExcel_UsRecord_RoutesToAstmTemplate()
        => _ui.RunAsync(async () =>
        {
            var today = DateTime.Today;
            await using (var db = await _factory.CreateDbContextAsync())
            {
                db.TestRecords.Add(new TestRecord
                {
                    RecId = "X-US",
                    Sn = "SN-X",
                    ModelName = "US-EXPORT",
                    LineNum = 1,
                    Standard = "US",
                    Unit = "CFM",
                    TestQ = 78.5,
                    TestVacuum = 22.5,
                    ExportP = 210,
                    ExportEta = "32.5",
                    ExportAirWatts = 48.2,
                    TestValue = "OK",
                    AddTime = today.AddHours(9),
                    SpecSnapshotJson = SpecSnapshot.From(
                        new VacuumModelSetting
                        {
                            Standard = TestStandard.US,
                            FlowUnit = FlowUnit.Cfm,
                            RotateVol = 120,
                            RatedFrequencyHz = 60
                        },
                        new CalibrationProfile()).ToJson()
                });
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(_factory), new ExcelReportExporter())
            {
                UseTimeRange = true,
                FromDate = today,
                ToDate = today
            };
            await vm.QueryAsync();
            string path = Path.Combine(_tempDir, "us-export.xlsx");
            try
            {
                Assert.Equal(path, await vm.ExportToExcelAsync(path));
                using var wb = new XLWorkbook(path);
                var summary = wb.Worksheet(1);
                Assert.Equal("ASTM F558", summary.Name);
                Assert.Equal("Air Flow(CFM)", summary.Cell(2, 7).GetString());
                Assert.Equal("Air Watts(AW)", summary.Cell(2, 11).GetString());
                Assert.Equal("X-US", summary.Cell(3, 1).GetString());
                Assert.Equal(78.5, summary.Cell(3, 7).GetDouble(), 3);
                Assert.Equal(48.2, summary.Cell(3, 11).GetDouble(), 3);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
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
