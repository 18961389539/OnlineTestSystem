using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 历史查询性能改造的回归测试：
/// · 分页统计只发一条 SUM(CASE WHEN ...) 聚合，且不再出现 COLLATE 包裹函数；
/// · SN/机型关键字走前缀匹配（转义通配符、大小写不敏感）；
/// · 测量项/规格版本筛选命中保存时写入的派生列，而不是全量拉内存解析 JSON；
/// · 老库升级后由启动回填补齐派生列。
/// </summary>
public class HistoryQueryIndexTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqlCaptureInterceptor _sql = new();
    private readonly TestDbFactory _factory;

    public HistoryQueryIndexTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_hist_idx_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "hist.db")}")
            .AddInterceptors(_sql)
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task PageQuery_UsesSingleAggregateCount_AndItemFilterIsSQLSide()
    {
        var repo = new OnlineTestRepository(_factory);
        var start = new DateTime(2026, 12, 30, 8, 0, 0);
        string snapshot = BuildSnapshot();

        await using (var db = _factory.CreateDbContext())
        {
            db.TestRecords.AddRange(
                Record("Q1", "SN-Q1", start, "NG", 70, 400, snapshot),
                Record("Q2", "SN-Q2", start.AddMinutes(1), "ng", 70, 400, snapshot),
                Record("OK1", "SN-OK1", start.AddMinutes(2), "OK", 50, 400, snapshot),
                Record("POWER-NG", "SN-POWER", start.AddMinutes(3), "NG", 50, 900, snapshot));
            await db.SaveChangesAsync();

            // 保存钩子必须写满派生列
            var stored = await db.TestRecords.AsNoTracking().SingleAsync(x => x.RecId == "Q1");
            Assert.NotNull(stored.MeasuredItemMask);
            Assert.NotNull(stored.NgItemMask);
            Assert.NotNull(stored.SpecVersionKey);
            Assert.NotEqual(0, stored.MeasuredItemMask!.Value & TestRecordItemIndex.BitOf(QualityStatisticsKeys.ItemFlow));
            Assert.NotEqual(0, stored.NgItemMask!.Value & TestRecordItemIndex.BitOf(QualityStatisticsKeys.ItemFlow));
            Assert.Equal(0, stored.NgItemMask!.Value & TestRecordItemIndex.BitOf(QualityStatisticsKeys.ItemPower));
        }

        _sql.Clear();
        var page = await repo.QueryRecordsPageAsync(new HistoryRecordQuery(
            FromInclusive: start,
            ToExclusive: start.AddHours(1),
            ModelName: "hist-model",
            Result: "NG",
            ItemKey: QualityStatisticsKeys.ItemFlow,
            ItemMustBeNg: true));

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.NgCount);
        Assert.Equal(0, page.OkCount);
        Assert.Equal(new[] { "Q2", "Q1" }, page.Records.Select(x => x.RecId));

        // 1 条聚合统计 + 1 条分页取数，不再有 3 次独立 COUNT
        var selects = _sql.Commands.Where(x => x.Contains("SELECT", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(2, selects.Count);
        Assert.Contains(selects, x => x.Contains("SUM(", StringComparison.OrdinalIgnoreCase)
                                     && x.Contains("CASE", StringComparison.OrdinalIgnoreCase)
                                     && x.Contains("WHEN", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(selects, x => x.Contains("COLLATE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task BySnKeyword_IsPrefixCaseInsensitive_AndEscapesWildcards()
    {
        var repo = new OnlineTestRepository(_factory);
        var t = new DateTime(2026, 12, 30, 9, 0, 0);
        string[] sns = { "SN-100", "XSN-100", "SN-1%AB", "SN-1XAB", "SN-1_2", "SN-1Y2" };

        await using (var db = _factory.CreateDbContext())
        {
            db.TestRecords.AddRange(sns.Select((sn, i) => new TestRecord
            {
                RecId = $"R{i}",
                Sn = sn,
                ModelName = "M",
                AddTime = t.AddSeconds(i),
                TestValue = "OK"
            }));
            await db.SaveChangesAsync();
        }

        async Task<string[]> Query(string keyword) =>
            (await repo.QueryRecordsAsync(new HistoryRecordQuery(QueryType: HistoryQueryType.BySn, Keyword: keyword)))
            .Select(x => x.Sn)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        // 前缀匹配：中间的 XSN-100 不命中；大小写不敏感
        Assert.Equal(
            new[] { "SN-1%AB", "SN-100", "SN-1XAB", "SN-1Y2", "SN-1_2" },
            await Query("sn-1"));
        // % 和 _ 按字面量匹配，不当通配符
        Assert.Equal(new[] { "SN-1%AB" }, await Query("SN-1%"));
        Assert.Equal(new[] { "SN-1_2" }, await Query("SN-1_"));

        _sql.Clear();
        _ = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            QueryType: HistoryQueryType.BySn, Keyword: "SN-1"));
        var sql = Assert.Single(_sql.Commands, x => x.Contains("testrecord", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("LIKE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ESCAPE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COLLATE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LegacyRows_AreBackfilledByBackgroundService_AndCompatibleQueryIsCorrectBeforeCompletion()
    {
        var backfill = new TestRecordIndexBackfillService(
            _factory, batchSize: 1, idlePause: TimeSpan.Zero, productionBusyPause: TimeSpan.Zero);
        var repo = new OnlineTestRepository(_factory, backfill);
        var start = new DateTime(2026, 12, 30, 10, 0, 0);
        string snapshot = BuildSnapshot();

        await using (var db = _factory.CreateDbContext())
        {
            db.TestRecords.Add(Record("LEGACY-Q", "SN-L1", start, "NG", 70, 400, snapshot));
            db.TestRecords.Add(Record("LEGACY-NG", "SN-L2", start.AddMinutes(1), "NG", 50, 400, snapshot));
            await db.SaveChangesAsync();

            // 模拟升级前的老行：派生列为 NULL
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE testrecord SET SpecVersionKey = NULL, MeasuredItemMask = NULL, NgItemMask = NULL");
        }

        // 初始化只建结构与状态表，不在启动路径同步回填历史记录。
        await using (var db = _factory.CreateDbContext())
            await DatabaseInitializer.InitializeAsync(db);
        await using (var db = _factory.CreateDbContext())
            Assert.Equal(2, await db.TestRecords.CountAsync(x => x.MeasuredItemMask == null));

        var progress = await backfill.InitializeAsync();
        Assert.False(backfill.IsComplete);
        Assert.False(progress.IsCompleted);

        // 回填未完成期间，测量项筛选仍要把未回填旧记录计算在内（兼容路径）。
        var flowBefore = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.ItemFlow, ItemMustBeNg: true));
        Assert.Equal(new[] { "LEGACY-Q" }, flowBefore.Select(x => x.RecId));

        var unknownBefore = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.UnknownReason, ItemMustBeNg: true));
        Assert.Equal(new[] { "LEGACY-NG" }, unknownBefore.Select(x => x.RecId));

        var expectedVersion = Record("probe", "SN-P", start, "NG", 70, 400, snapshot);
        TestRecordItemIndex.ApplyTo(expectedVersion);
        var versionBefore = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            SpecVersionKey: expectedVersion.SpecVersionKey));
        Assert.Equal(2, versionBefore.Count);

        var compatiblePage = await repo.QueryRecordsPageAsync(new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.ItemFlow, ItemMustBeNg: true));
        Assert.Equal(1, compatiblePage.TotalCount);
        Assert.Equal(0, compatiblePage.OkCount);
        Assert.Equal(1, compatiblePage.NgCount);
        Assert.Equal("LEGACY-Q", Assert.Single(compatiblePage.Records).RecId);

        var compatibleCounts = await repo.GetRecordCountsAsync(new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.ItemFlow, ItemMustBeNg: true));
        Assert.Equal((1, 0, 1), compatibleCounts);

        // 后台回填完成后，老行派生列补齐，查询结果保持一致。
        var done = await backfill.RunAsync();
        Assert.True(done.IsCompleted);
        Assert.Equal(2, done.Processed);
        Assert.True(backfill.IsComplete);

        await using (var db = _factory.CreateDbContext())
        {
            var backfilled = await db.TestRecords.AsNoTracking().ToListAsync();
            Assert.All(backfilled, r =>
            {
                Assert.NotNull(r.MeasuredItemMask);
                Assert.NotNull(r.NgItemMask);
                Assert.NotNull(r.SpecVersionKey);
            });
        }

        var flowAfter = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.ItemFlow, ItemMustBeNg: true));
        Assert.Equal(new[] { "LEGACY-Q" }, flowAfter.Select(x => x.RecId));

        var unknownAfter = await repo.QueryRecordsAsync(new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.UnknownReason, ItemMustBeNg: true));
        Assert.Equal(new[] { "LEGACY-NG" }, unknownAfter.Select(x => x.RecId));
    }

    private static string BuildSnapshot()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "HIST-MODEL",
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
        return SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
    }

    private static TestRecord Record(
        string id,
        string sn,
        DateTime time,
        string result,
        double q,
        double power,
        string snapshot) => new()
    {
        RecId = id,
        Sn = sn,
        ModelName = "HIST-MODEL",
        LineNum = 1,
        AddTime = time,
        TestValue = result,
        TestQ = q,
        TestOpenPower = power,
        TestOpenCurrent = 2,
        TestVacuum = 10,
        Unit = "L/s",
        SpecSnapshotJson = snapshot
    };

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = new();

        public void Clear() => Commands.Clear();

        private void Capture(DbCommand command) => Commands.Add(command.CommandText);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Capture(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Capture(command);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
