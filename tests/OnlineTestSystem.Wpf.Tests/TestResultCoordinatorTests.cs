using System.Data.Common;
using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 测试结果协调器验收：正常落库只提交一次主业务事务，失败进入待补存且补存不覆盖当前班次号，
/// 主记录保存 P95 控制在 80 ms 以内。
/// </summary>
[Collection(WpfCollection.Name)]
public class TestResultCoordinatorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly CoordinatorWriteInterceptor _interceptor = new();
    private readonly TransactionCounter _transactions = new();
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;
    private readonly PendingTestRecordStore _pending;
    private readonly TestResultCoordinator _coordinator;

    public TestResultCoordinatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_coordinator_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "coordinator.db")}")
            .AddInterceptors(_interceptor, _transactions)
            .Options;
        _factory = new TestDbFactory(options);

        using (var db = _factory.CreateDbContext())
            db.Database.EnsureCreated();

        _repo = new OnlineTestRepository(_factory);
        _pending = new PendingTestRecordStore(Path.Combine(_tempDir, "pending"));
        _coordinator = new TestResultCoordinator(_repo, _pending);
    }

    [Fact]
    public async Task SaveAsync_WritesRecordStatsAndShiftInOneMainTransaction()
    {
        await _repo.SaveShiftSerialNumberAsync("SHIFT-A");
        _interceptor.Reset();
        _transactions.Reset();

        var outcome = await _coordinator.SaveAsync(Record("C-001", "OK"), "SHIFT-B");

        Assert.True(outcome.Persisted);
        Assert.Null(outcome.Error);
        Assert.Equal(0, outcome.PendingCount);
        Assert.NotNull(outcome.Statistics);
        Assert.Equal("SHIFT-B", outcome.Statistics!.SerialNumber);
        Assert.Equal(1, outcome.Statistics.TotalNum);
        Assert.Equal(1, _interceptor.SaveChangesCalls);
        Assert.Equal(1, _transactions.Committed);
        Assert.Equal(0, _pending.Count());
    }

    [Fact]
    public async Task SaveAsync_FailureQueuesRecord_ReplayDoesNotOverwriteCurrentShift()
    {
        await _repo.SaveShiftSerialNumberAsync("SHIFT-CURRENT");
        _interceptor.FailWrites = true;

        var outcome = await _coordinator.SaveAsync(Record("C-FAIL-1", "OK"), "SHIFT-OLD");

        Assert.False(outcome.Persisted);
        Assert.NotNull(outcome.Error);
        Assert.Equal(1, outcome.PendingCount);
        Assert.Equal(1, _pending.Count());

        await using (var db = await _factory.CreateDbContextAsync())
        {
            Assert.Empty(await db.TestRecords.ToListAsync());
            var stats = await db.ShiftStatistics.AsNoTracking().SingleAsync();
            Assert.Equal("SHIFT-CURRENT", stats.SerialNumber);
            Assert.Equal(0, stats.TotalNum);
        }

        _interceptor.FailWrites = false;
        await _repo.SaveShiftSerialNumberAsync("SHIFT-CURRENT");

        var replay = await _coordinator.ReplayAsync();

        Assert.Equal(1, replay.Saved);
        Assert.Equal(0, replay.Remaining);
        Assert.Null(replay.Error);
        Assert.Equal(0, _pending.Count());

        await using (var db = await _factory.CreateDbContextAsync())
        {
            Assert.Single(await db.TestRecords.ToListAsync());
            var stats = await db.ShiftStatistics.AsNoTracking().SingleAsync();
            Assert.Equal("SHIFT-CURRENT", stats.SerialNumber);
            Assert.Equal(1, stats.TotalNum);
        }
    }

    [Fact]
    public async Task SaveAsync_MainRecordP95_StaysUnder80Ms()
    {
        const int warmup = 5;
        const int samples = 60;
        for (int i = 0; i < warmup; i++)
            Assert.True((await _coordinator.SaveAsync(Record($"C-WARM-{i}", "OK"), "SHIFT-P95")).Persisted);

        var timings = new List<double>(samples);
        for (int i = 0; i < samples; i++)
        {
            var sw = Stopwatch.StartNew();
            var outcome = await _coordinator.SaveAsync(
                Record($"C-PERF-{i}", i % 2 == 0 ? "OK" : "NG"), "SHIFT-P95");
            sw.Stop();
            Assert.True(outcome.Persisted);
            timings.Add(sw.Elapsed.TotalMilliseconds);
        }

        timings.Sort();
        double p95 = timings[(int)Math.Ceiling(samples * 0.95) - 1];
        Assert.True(p95 < 80, $"Main record save P95 = {p95:F1} ms, exceeds 80 ms");
    }

    private static TestRecord Record(string recId, string result) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = "C3003-B3",
        TestQ = 50,
        TestValue = result,
        AddTime = DateTime.Now
    };

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class CoordinatorWriteInterceptor : SaveChangesInterceptor
    {
        private int _saveChangesCalls;

        public bool FailWrites { get; set; }
        public int SaveChangesCalls => Volatile.Read(ref _saveChangesCalls);

        public void Reset() => Interlocked.Exchange(ref _saveChangesCalls, 0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _saveChangesCalls);
            if (FailWrites) throw new IOException("Synthetic storage failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TransactionCounter : DbTransactionInterceptor
    {
        private int _committed;

        public int Committed => Volatile.Read(ref _committed);

        public void Reset() => Interlocked.Exchange(ref _committed, 0);

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _committed);
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
