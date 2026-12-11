using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class SqliteRepositoryAndExportTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public SqliteRepositoryAndExportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "test.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Repository_PasswordModelRecordAndStatsLifecycle_Works()
    {
        var repo = new OnlineTestRepository(_factory);

        await using (var db = _factory.CreateDbContext())
        {
            var stored = await db.Passwords.FirstAsync();
            Assert.True(OnlineTestSystem.Core.Services.PasswordHasher.IsHashed(stored.PasswordValue));
        }

        Assert.True(await repo.VerifyPasswordAsync("123456"));
        Assert.False(await repo.VerifyPasswordAsync("wrong"));
        Assert.True(await repo.ChangePasswordAsync("123456", "654321"));
        Assert.True(await repo.VerifyPasswordAsync("654321"));
        Assert.False(await repo.VerifyPasswordAsync("123456"));

        // 模拟老库明文密码在校验时自动升级为 PBKDF2 哈希
        await using (var db = _factory.CreateDbContext())
        {
            var row = await db.Passwords.FirstAsync();
            row.PasswordValue = "legacy999";
            await db.SaveChangesAsync();
        }
        Assert.True(await repo.VerifyPasswordAsync("legacy999"));
        await using (var db = _factory.CreateDbContext())
        {
            var row = await db.Passwords.FirstAsync();
            Assert.True(OnlineTestSystem.Core.Services.PasswordHasher.IsHashed(row.PasswordValue));
        }

        var stats = await repo.RecordTestResultAndUpdateStatsAsync(new TestRecord
        {
            RecId = "20261204140000",
            Sn = "SN001",
            ModelName = "C3003-B3",
            TestOpenPower = 690,
            TestQ = 25.5,
            TestValue = "OK",
            Unit = "L/s"
        });
        Assert.Equal(1, stats.TotalNum);
        Assert.Equal(1, stats.OkNum);
        Assert.Equal(100.0, stats.OkPercent);

        var queried = await repo.QueryRecordsAsync(HistoryQueryType.BySn, "SN001", null, null);
        Assert.Single(queried);

        var reset = await repo.ResetShiftStatisticsAsync();
        Assert.Equal(0, reset.TotalNum);
        Assert.Equal(0, reset.OkNum);
    }

    [Fact]
    public async Task GetRecordsBySn_IsExactOrderedAndLimited()
    {
        var repo = new OnlineTestRepository(_factory);
        var t = new DateTime(2026, 12, 4, 9, 0, 0);

        await using (var db = _factory.CreateDbContext())
        {
            db.TestRecords.AddRange(
                new TestRecord { RecId = "R1", Sn = "SN-A", ModelName = "M", AddTime = t, TestValue = "NG" },
                new TestRecord { RecId = "R2", Sn = "SN-A", ModelName = "M", AddTime = t.AddMinutes(2), TestValue = "OK" },
                new TestRecord { RecId = "R3", Sn = "SN-A", ModelName = "M", AddTime = t.AddMinutes(1), TestValue = "OK" },
                new TestRecord { RecId = "R4", Sn = "SN-AB", ModelName = "M", AddTime = t.AddMinutes(3), TestValue = "OK" });
            await db.SaveChangesAsync();
        }

        var rows = await repo.GetRecordsBySnAsync("SN-A", 50);
        Assert.Equal(3, rows.Count);
        Assert.Equal("R2", rows[0].RecId);
        Assert.Equal("R3", rows[1].RecId);
        Assert.Equal("R1", rows[2].RecId);
        Assert.All(rows, row => Assert.Equal("SN-A", row.Sn));

        var limited = await repo.GetRecordsBySnAsync("SN-A", 2);
        Assert.Equal(2, limited.Count);

        // 精确匹配：不能把 SN-AB 也带出来
        Assert.Empty(await repo.GetRecordsBySnAsync("SN", 50));
    }

    [Fact]
    public async Task GetRecordsBySn_IsCaseInsensitive()
    {
        var repo = new OnlineTestRepository(_factory);
        var t = new DateTime(2026, 12, 4, 11, 0, 0);

        await using (var db = _factory.CreateDbContext())
        {
            db.TestRecords.Add(new TestRecord
            {
                RecId = "R10",
                Sn = "sn-x",
                ModelName = "M",
                AddTime = t,
                TestValue = "OK"
            });
            await db.SaveChangesAsync();
        }

        var rows = await repo.GetRecordsBySnAsync("SN-X", 50);
        Assert.Single(rows);
        Assert.Equal("sn-x", rows[0].Sn);
    }

    [Fact]
    public async Task QueryRecords_NgOnlyCountsAndPaging_Work()
    {
        var repo = new OnlineTestRepository(_factory);
        var t = new DateTime(2026, 12, 5, 8, 0, 0);

        await using (var db = _factory.CreateDbContext())
        {
            db.TestRecords.AddRange(
                new TestRecord { RecId = "P1", Sn = "S1", ModelName = "M", AddTime = t, TestValue = "OK" },
                new TestRecord { RecId = "N1", Sn = "S2", ModelName = "M", AddTime = t.AddMinutes(1), TestValue = "NG" },
                new TestRecord { RecId = "N2", Sn = "S3", ModelName = "M", AddTime = t.AddMinutes(2), TestValue = "ng" },
                new TestRecord { RecId = "P2", Sn = "S4", ModelName = "M", AddTime = t.AddMinutes(3), TestValue = "OK" });
            await db.SaveChangesAsync();
        }

        var counts = await repo.GetRecordCountsAsync(HistoryQueryType.All, null, null, null);
        Assert.Equal(4, counts.Total);
        Assert.Equal(2, counts.Ok);
        Assert.Equal(2, counts.Ng);

        var ngRows = await repo.QueryRecordsAsync(HistoryQueryType.All, null, null, null, ngOnly: true);
        Assert.Equal(2, ngRows.Count);
        Assert.All(ngRows, row => Assert.Equal("NG", row.TestValue, StringComparer.OrdinalIgnoreCase));

        var page1 = await repo.QueryRecordsPagedAsync(
            HistoryQueryType.All, null, null, null, maxRows: 1, skipRows: 0, ngOnly: true);
        Assert.Equal(2, page1.TotalCount);
        Assert.Single(page1.Records);
        Assert.Equal("N2", page1.Records[0].RecId);

        var page2 = await repo.QueryRecordsPagedAsync(
            HistoryQueryType.All, null, null, null, maxRows: 1, skipRows: 1, ngOnly: true);
        Assert.Single(page2.Records);
        Assert.Equal("N1", page2.Records[0].RecId);
    }

    [Fact]
    public async Task QueryRecords_QualityDrilldownPreservesExactFilters()
    {
        var repo = new OnlineTestRepository(_factory);
        var start = new DateTime(2026, 12, 6, 9, 0, 0);
        string snapshot;
        string alternateSnapshot;

        await using (var db = _factory.CreateDbContext())
        {
            var model = new VacuumModelSetting
            {
                ModelName = "DRILL-MODEL",
                LineNum = 1,
                EnableOpenTest = true,
                EnableVacTest = false,
                QLo = 40,
                QHi = 60,
                OpenPowerLo = 0,
                OpenPowerHi = 800,
                OpenCurLo = 0,
                OpenCurHi = 10
            };
            db.VacuumSettings.Add(model);
            await db.SaveChangesAsync();

            snapshot = SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
            model.QHi = 80;
            alternateSnapshot = SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

            db.TestRecords.AddRange(
                Record("Q1", 1, start, "NG", 70, 400, snapshot),
                Record("Q2-LINE2", 2, start.AddMinutes(1), "NG", 70, 400, snapshot),
                Record("OK1", 1, start.AddMinutes(2), "OK", 50, 400, snapshot),
                Record("POWER-NG", 1, start.AddMinutes(3), "NG", 50, 900, snapshot),
                Record("AT-END", 1, start.AddHours(1), "NG", 70, 400, snapshot),
                Record("UNKNOWN-NG", 1, start.AddMinutes(4), "NG", 50, 400, snapshot),
                Record("OTHER-SPEC", 1, start.AddMinutes(5), "OK", 75, 400, alternateSnapshot));
            await db.SaveChangesAsync();
        }

        var page = await repo.QueryRecordsPageAsync(new HistoryRecordQuery(
            FromInclusive: start,
            ToExclusive: start.AddHours(1),
            ModelName: "DRILL-MODEL",
            LineNum: 1,
            Result: "NG",
            ItemKey: QualityStatisticsKeys.ItemFlow,
            ItemMustBeNg: true),
            maxRows: 20);

        var row = Assert.Single(page.Records);
        Assert.Equal("Q1", row.RecId);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(1, page.NgCount);
        Assert.Equal(0, page.OkCount);

        var unknown = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            FromInclusive: start,
            ToExclusive: start.AddHours(1),
            ModelName: "DRILL-MODEL",
            LineNum: 1,
            Result: "NG",
            ItemKey: QualityStatisticsKeys.UnknownReason,
            ItemMustBeNg: true));
        Assert.Equal(new[] { "UNKNOWN-NG" }, unknown.Select(x => x.RecId));

        var quality = await new QualityStatisticsService(_factory).BuildAsync(
            new QualityQuery(start.Date, start.Date, "DRILL-MODEL"));
        string versionKey = Assert.Single(
            quality.Capability.Where(x =>
                x.ItemKey == QualityStatisticsKeys.ItemFlow
                && x.SpecFrom == start)).SpecVersionKey!;
        var capability = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            FromInclusive: start,
            ToExclusive: start.AddHours(2),
            ModelName: "DRILL-MODEL",
            LineNum: 1,
            ItemKey: QualityStatisticsKeys.ItemFlow,
            SpecVersionKey: versionKey));

        Assert.Contains(capability, x => x.RecId == "AT-END");
        Assert.DoesNotContain(capability, x => x.RecId == "OTHER-SPEC");
        Assert.Equal(5, capability.Count);

        TestRecord Record(
            string id,
            int line,
            DateTime time,
            string result,
            double q,
            double power,
            string spec) => new()
        {
            RecId = id,
            Sn = $"SN-{id}",
            ModelName = "DRILL-MODEL",
            LineNum = line,
            AddTime = time,
            TestValue = result,
            TestQ = q,
            TestOpenPower = power,
            TestOpenCurrent = 2,
            TestVacuum = 10,
            Unit = "L/s",
            SpecSnapshotJson = spec
        };
    }

    [Fact]
    public async Task Defaults_UseRealHardware_NotMock()
    {
        // 回归 P0-5：Mock 默认开启会让产线忘关模拟就「测」出假数据。
        Assert.False(new AppRuntimeSettings().UseMockHardware);

        using var db = _factory.CreateDbContext();
        var runtime = await db.RuntimeSettings.FirstAsync();
        Assert.False(runtime.UseMockHardware);
    }

    [Fact]
    public async Task ConcurrentResultWrites_DoNotLoseShiftStatistics()
    {
        var repo = new OnlineTestRepository(_factory);
        var writes = Enumerable.Range(0, 40).Select(index =>
            repo.RecordTestResultAndUpdateStatsAsync(new TestRecord
            {
                RecId = $"CONCURRENT-{index:D3}",
                Sn = $"SN-{index:D3}",
                ModelName = "C3003-B3",
                TestValue = index % 2 == 0 ? "OK" : "NG"
            }));

        await Task.WhenAll(writes);

        var stats = await repo.GetShiftStatisticsAsync();
        Assert.Equal(40, stats.TotalNum);
        Assert.Equal(20, stats.OkNum);
        Assert.Equal(20, stats.NgNum);

        await using var db = _factory.CreateDbContext();
        Assert.Equal(40, await db.TestRecords.CountAsync());
    }

    [Fact]
    public async Task Configuration_CannotDeleteTheLastModel()
    {
        var repo = new OnlineTestRepository(_factory);
        var models = await repo.GetAllModelsAsync();

        Assert.True(await repo.DeleteModelAsync(models[0].Id));
        await Assert.ThrowsAsync<OnlineTestSystem.Core.Services.TestConfigurationException>(
            () => repo.DeleteModelAsync(models[1].Id));
        Assert.Single(await repo.GetAllModelsAsync());
    }

    [Fact]
    public async Task Configuration_MissingActiveModelAndCalibrationFailClosed()
    {
        var repo = new OnlineTestRepository(_factory);

        await using (var db = _factory.CreateDbContext())
        {
            var runtime = await db.RuntimeSettings.SingleAsync();
            runtime.ActiveModelName = "DOES-NOT-EXIST";
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<OnlineTestSystem.Core.Services.TestConfigurationException>(
            () => repo.GetActiveModelAsync());

        await using (var db = _factory.CreateDbContext())
        {
            await db.CalibrationProfiles.ExecuteDeleteAsync();
        }
        await Assert.ThrowsAsync<OnlineTestSystem.Core.Services.TestConfigurationException>(
            () => repo.GetCalibrationProfilesAsync());
    }

    [Fact]
    public async Task DeleteActiveModel_FallsBackToAnotherModel_AndLegacyEnsureCreatedDbUpgrades()
    {
        var repo = new OnlineTestRepository(_factory);
        var active = await repo.GetActiveModelAsync();
        Assert.Equal("C3003-B3", active.ModelName);

        Assert.True(await repo.DeleteModelAsync(active.Id));
        var fallback = await repo.GetActiveModelAsync();
        Assert.NotEqual("C3003-B3", fallback.ModelName);

        var legacyDbPath = Path.Combine(_tempDir, "ensure_created.db");
        var legacyOpt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={legacyDbPath}").Options;
        await using (var db = new AppDbContext(legacyOpt))
        {
            await db.Database.EnsureCreatedAsync();
        }
        await using (var db = new AppDbContext(legacyOpt))
        {
            await DatabaseInitializer.InitializeAsync(db);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
