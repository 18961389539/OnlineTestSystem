using System.IO;
using ClosedXML.Excel;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class HistoryLightweightListTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task HistoryList_UsesLightweightRows_AndLoadsFullRecordOnDemand()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
            var start = new DateTime(2026, 12, 30, 8, 0, 0);
            string snapshot = SpecSnapshot.From(
                new VacuumModelSetting
                {
                    ModelName = "HIST-VM",
                    QLo = 40,
                    QHi = 60,
                    OpenPowerLo = 0,
                    OpenPowerHi = 800,
                    OpenCurLo = 0,
                    OpenCurHi = 10,
                    EnableOpenTest = true,
                    EnableVacTest = true
                },
                new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                var rows = new List<TestRecord>(260);
                for (int i = 0; i < 260; i++)
                {
                    rows.Add(new TestRecord
                    {
                        RecId = $"H{i:D4}",
                        Sn = $"SN-{i:D4}",
                        ModelName = "HIST-VM",
                        LineNum = 1,
                        AddTime = start.AddSeconds(i),
                        TestValue = i % 2 == 0 ? "OK" : "NG",
                        TestQ = 50 + i * 0.01,
                        TestOpenPower = 400,
                        TestOpenCurrent = 2,
                        TestVacuum = 10,
                        Unit = "L/s",
                        SpecSnapshotJson = i == 259 ? snapshot : "{}"
                    });
                }
                db.TestRecords.AddRange(rows);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true,
                FromDate = start.Date,
                ToDate = start.Date
            };
            Assert.Equal(HistoryQueryViewModel.DefaultPageSize, vm.PageSize);
            Assert.Equal(new[] { 100, 200, 500 }, vm.PageSizeOptions);

            await vm.QueryAsync();
            Assert.Equal(260, vm.TotalRecordCount);
            Assert.Equal(200, vm.Records.Count);
            Assert.All(vm.Records, r => Assert.IsType<HistoryRecordRow>(r));
            Assert.Null(vm.SelectedRow);

            var selected = vm.Records[0];
            Assert.Equal("H0259", selected.RecId);
            vm.SelectedRow = selected;
            Assert.True(vm.HasSelectedRecord);
            Assert.Null(vm.SelectedRecord);

            // 详情按需加载完整记录：规格快照等大字段此时才取回。
            var full = await vm.GetSelectedRecordAsync();
            Assert.NotNull(full);
            Assert.Equal(selected.RecId, full!.RecId);
            Assert.Equal(snapshot, full.SpecSnapshotJson);
            Assert.Same(full, vm.SelectedRecord);

            await vm.OpenDetailCommand.ExecuteAsync(null);
            Assert.True(vm.IsDetailOpen);
            Assert.Equal("SN-0259", vm.Detail.SnText);
            Assert.True(vm.Detail.HasDetail);

            vm.PageSize = 100;
            await vm.QueryAsync();
            Assert.Equal(100, vm.Records.Count);
            await vm.LoadMoreCommand.ExecuteAsync(null);
            Assert.Equal(200, vm.Records.Count);
            await vm.LoadMoreCommand.ExecuteAsync(null);
            Assert.Equal(260, vm.Records.Count);
            Assert.False(vm.CanLoadMore);

            // 表内筛选仍然有效（作用于轻量行的 RecId/Sn/ModelName）。
            vm.RecordFilter = "H0259";
            Assert.Equal(1, vm.VisibleRecordCount);
        });

    [Fact]
    public Task HistoryLoadMore_ReusesStatistics_AndCapsLoadedRows()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
            var start = new DateTime(2026, 12, 30, 8, 0, 0);
            const int total = HistoryQueryViewModel.MaxLoadedRecords + 1;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                var rows = new List<TestRecord>(total);
                for (int i = 0; i < total; i++)
                {
                    rows.Add(new TestRecord
                    {
                        RecId = $"M{i:D5}",
                        Sn = $"SN-{i:D5}",
                        ModelName = "HIST-CAP",
                        LineNum = 1,
                        AddTime = start.AddSeconds(i),
                        TestValue = i % 4 == 0 ? "NG" : "OK",
                        TestQ = 50,
                        Unit = "L/s",
                        SpecSnapshotJson = "{}"
                    });
                }
                db.TestRecords.AddRange(rows);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true,
                FromDate = start.Date,
                ToDate = start.Date,
                PageSize = 500
            };
            await vm.QueryAsync();
            Assert.Equal(total, vm.TotalRecordCount);
            int ok = vm.QueryOkCount;
            int ng = vm.QueryNgCount;
            Assert.Equal(500, vm.Records.Count);
            Assert.True(vm.CanLoadMore);

            await vm.LoadMoreCommand.ExecuteAsync(null);
            await vm.LoadMoreCommand.ExecuteAsync(null);
            await vm.LoadMoreCommand.ExecuteAsync(null);

            Assert.Equal(HistoryQueryViewModel.MaxLoadedRecords, vm.Records.Count);
            Assert.False(vm.CanLoadMore);
            // 加载更多复用首屏统计，不重新计数。
            Assert.Equal(total, vm.TotalRecordCount);
            Assert.Equal(ok, vm.QueryOkCount);
            Assert.Equal(ng, vm.QueryNgCount);
            Assert.Contains(HistoryQueryViewModel.MaxLoadedRecords.ToString(), vm.StatusText);
            Assert.Equal(vm.Records.Count, vm.Records.Select(r => r.RecId).Distinct().Count());
        });

    [Fact]
    public Task HistoryExport_AllMatchingOverTemplateLimit_UsesBatchedPath_AndWritesAllRows()
        => ui.RunAsync(async () =>
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
            var start = new DateTime(2026, 12, 30, 8, 0, 0);
            const int total = ExportPolicy.TemplateMaxRecords + 50;
            string snapshot = SpecSnapshot.From(
                new VacuumModelSetting
                {
                    ModelName = "BIG-VM",
                    EnableOpenTest = true,
                    EnableVacTest = true,
                    QLo = 40,
                    QHi = 60,
                    OpenPowerLo = 0,
                    OpenPowerHi = 800,
                    OpenCurLo = 0,
                    OpenCurHi = 10
                },
                new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.EnsureCreatedAsync();
                var rows = new List<TestRecord>(total);
                for (int i = 0; i < total; i++)
                {
                    rows.Add(new TestRecord
                    {
                        RecId = $"B{i:D5}",
                        Sn = $"SN-{i:D5}",
                        ModelName = "BIG-VM",
                        LineNum = 1,
                        AddTime = start.AddSeconds(i),
                        TestValue = i % 10 == 0 ? "NG" : "OK",
                        TestQ = 50,
                        TestOpenPower = 400,
                        TestOpenCurrent = 2,
                        TestVacuum = 10,
                        Unit = "L/s",
                        Standard = "CN",
                        SpecSnapshotJson = snapshot
                    });
                }
                db.TestRecords.AddRange(rows);
                await db.SaveChangesAsync();
            }

            var vm = new HistoryQueryViewModel(new OnlineTestRepository(factory), new ExcelReportExporter())
            {
                UseTimeRange = true,
                FromDate = start.Date,
                ToDate = start.Date
            };
            await vm.QueryAsync();
            Assert.Equal(total, vm.TotalRecordCount);
            vm.ExportAllMatching = true;

            string path = Path.Combine(Path.GetTempPath(), $"ots_wpf_big_export_{Guid.NewGuid():N}.xlsx");
            try
            {
                string? result = await vm.ExportToExcelAsync(path);
                Assert.Equal(path, result);
                Assert.False(vm.HasStatusError, vm.StatusText);
                Assert.Contains(total.ToString(), vm.StatusText);
                Assert.True(File.Exists(path));
                using var wb = new XLWorkbook(path);
                Assert.True(wb.Worksheets.Count >= 2);
                Assert.Equal(total + 2, wb.Worksheet(2).LastRowUsed()!.RowNumber());
                Assert.False(vm.IsExporting);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
