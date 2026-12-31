using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 启动历史索引回填改造验收测试：
/// · 启动只建结构/探测状态，不同步回填历史记录；
/// · 回填查询命中未回填行的部分索引；
/// · 已完成回填后再次启动只读状态表、不再扫描历史表；
/// · 中途退出可继续，进度与 LastRecId 持久化；
/// · 生产测试进行中自动暂停让路；
/// · 回填未完成期间历史筛选/计数/导出均走兼容路径，结果不缺失。
/// </summary>
public class HistoryIndexBackfillTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqlCaptureInterceptor _sql = new();
    private readonly TestDbFactory _factory;
    private readonly DateTime _start = new(2026, 12, 30, 8, 0, 0);
    private readonly string _snapshot;

    public HistoryIndexBackfillTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_backfill_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "backfill.db")}")
            .AddInterceptors(_sql)
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _snapshot = BuildSnapshot();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task PendingQuery_UsesPartialIndex_AndCompletedStartupSkipsHistoryTable()
    {
        await SeedLegacyAsync(3);
        var service = FastService(batchSize: 2);
        await service.RunAsync();
        Assert.True(service.IsComplete);

        // 1) 回填查询计划命中针对未回填行的部分索引。
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "EXPLAIN QUERY PLAN SELECT \"AddTime\", \"RecId\" FROM \"testrecord\" " +
                "WHERE \"MeasuredItemMask\" IS NULL ORDER BY \"AddTime\", \"RecId\" LIMIT 500";
            var details = new List<string>();
            await using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    details.Add(reader.GetValue(3)?.ToString() ?? string.Empty);
            }
            Assert.Contains(details, d => d.Contains("IX_testrecord_backfill_pending", StringComparison.OrdinalIgnoreCase));
        }

        // 2) 已完成回填后再次初始化：只读 backfill_state，不再探测/扫描 testrecord。
        var restarted = FastService(batchSize: 2);
        _sql.Clear();
        var progress = await restarted.InitializeAsync();
        Assert.True(restarted.IsComplete);
        Assert.True(progress.IsCompleted);
        Assert.Equal(3, progress.Processed);
        Assert.DoesNotContain(_sql.Commands, c => c.Contains("MeasuredItemMask", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(_sql.Commands, c => c.Contains("FROM \"testrecord\"", StringComparison.OrdinalIgnoreCase));

        _sql.Clear();
        var again = await restarted.RunAsync();
        Assert.True(again.IsCompleted);
        Assert.Empty(_sql.Commands);
    }

    [Fact]
    public async Task InterruptedBackfill_ResumesFromPersistedProgress()
    {
        await SeedLegacyAsync(5);
        var first = FastService(batchSize: 2);
        using var cts = new CancellationTokenSource();
        first.ProgressChanged += p =>
        {
            if (p.Processed >= 2) cts.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.RunAsync(cts.Token));
        Assert.False(first.IsComplete);

        var persisted = first.Progress;
        Assert.Equal(2, persisted.Processed);
        Assert.False(persisted.IsCompleted);
        Assert.False(string.IsNullOrWhiteSpace(persisted.LastRecId));

        await using (var db = await _factory.CreateDbContextAsync())
            Assert.Equal(3, await db.TestRecords.CountAsync(x => x.MeasuredItemMask == null));

        // 模拟重启：新服务实例从状态表恢复进度并继续处理剩余行。
        var resumed = FastService(batchSize: 2);
        var init = await resumed.InitializeAsync();
        Assert.False(resumed.IsComplete);
        Assert.Equal(2, init.Processed);
        Assert.Equal(persisted.LastRecId, init.LastRecId);

        var done = await resumed.RunAsync();
        Assert.True(done.IsCompleted);
        Assert.True(resumed.IsComplete);
        Assert.Equal(5, done.Processed);
        Assert.Equal(5, done.Total);

        await using (var db = await _factory.CreateDbContextAsync())
            Assert.Equal(0, await db.TestRecords.CountAsync(x => x.MeasuredItemMask == null));
    }

    [Fact]
    public async Task Backfill_PausesWhileProductionActive_ThenCompletes()
    {
        await SeedLegacyAsync(4);
        var service = new TestRecordIndexBackfillService(
            _factory,
            batchSize: 2,
            idlePause: TimeSpan.Zero,
            productionBusyPause: TimeSpan.FromMilliseconds(20));
        bool busy = true;
        var run = service.RunAsync(isProductionActive: () => busy);

        await Task.Delay(120);
        Assert.False(service.IsComplete);
        Assert.Equal(0, service.Progress.Processed);

        busy = false;
        var done = await run;
        Assert.True(done.IsCompleted);
        Assert.Equal(4, done.Processed);
    }

    [Fact]
    public async Task CompatibilityPath_CoversCountsAndExportWhileBackfillIncomplete()
    {
        await SeedLegacyAsync(4); // LEGACY-0(Q-OK), LEGACY-1(Q-NG), LEGACY-2(Q-OK), LEGACY-3(无测量项 NG)
        var service = FastService(batchSize: 10);
        await service.InitializeAsync();
        Assert.False(service.IsComplete);
        var repo = new OnlineTestRepository(_factory, service);
        var query = new HistoryRecordQuery(
            ItemKey: QualityStatisticsKeys.ItemFlow,
            ItemMustBeNg: true);

        var counts = await repo.GetFrozenRecordCountsAsync(query, await repo.GetMaxRowIdAsync());
        Assert.Equal((1, 0, 1), counts);

        var reader = repo.CreateExportBatchReader();
        var collected = new List<string>();
        await foreach (var batch in reader.ReadAsync(query, await repo.GetMaxRowIdAsync(), batchSize: 1))
            collected.AddRange(batch.Select(x => x.RecId));
        Assert.Equal(new[] { "LEGACY-1" }, collected);

        var done = await service.RunAsync();
        Assert.True(done.IsCompleted);
        var afterCounts = await repo.GetFrozenRecordCountsAsync(query, await repo.GetMaxRowIdAsync());
        Assert.Equal(counts, afterCounts);
    }

    private TestRecordIndexBackfillService FastService(int batchSize) => new(
        _factory,
        batchSize: batchSize,
        idlePause: TimeSpan.Zero,
        productionBusyPause: TimeSpan.Zero);

    private async Task SeedLegacyAsync(int count)
    {
        await using (var db = await _factory.CreateDbContextAsync())
        {
            for (int i = 0; i < count; i++)
            {
                bool isLast = i == count - 1;
                db.TestRecords.Add(new TestRecord
                {
                    RecId = $"LEGACY-{i}",
                    Sn = $"SN-L{i}",
                    ModelName = "HIST-MODEL",
                    LineNum = 1,
                    AddTime = _start.AddMinutes(i),
                    TestValue = (i % 2 == 1 || isLast) ? "NG" : "OK",
                    TestQ = (i % 2 == 1 && !isLast) ? 70 : 50,
                    TestOpenPower = 400,
                    TestOpenCurrent = 2,
                    TestVacuum = 10,
                    Unit = "L/s",
                    SpecSnapshotJson = _snapshot
                });
            }
            await db.SaveChangesAsync();

            // 模拟升级前老库：派生列全部为 NULL。
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE testrecord SET SpecVersionKey = NULL, MeasuredItemMask = NULL, NgItemMask = NULL");
        }
        _sql.Clear();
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
