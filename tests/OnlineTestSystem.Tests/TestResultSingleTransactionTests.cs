using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 主结果落库事务：测试记录、产量与班次号必须在同一次 SaveChanges/事务内提交，
/// 重复提交幂等，补存旧记录不得覆盖当前班次号。
/// </summary>
public class TestResultSingleTransactionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WriteCounters _counters = new();
    private readonly TransactionCounter _transactions = new();
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public TestResultSingleTransactionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_single_tx_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "single.db")}")
            .AddInterceptors(_counters, _transactions)
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task RecordWithShift_MergesRecordStatsAndShiftIntoOneSaveAndOneCommit()
    {
        await SeedShiftAsync("SHIFT-A");
        _counters.Reset();
        _transactions.Reset();

        var stats = await _repo.RecordTestResultAndUpdateStatsAsync(
            Record("TX-001", "OK"), "SHIFT-B");

        Assert.Equal("SHIFT-B", stats.SerialNumber);
        Assert.Equal(1, stats.TotalNum);
        Assert.Equal(1, stats.OkNum);
        Assert.Equal(1, _counters.SaveChangesCalls);
        Assert.Equal(1, _transactions.Committed);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TestRecords.CountAsync(x => x.RecId == "TX-001"));
        var stored = await db.ShiftStatistics.AsNoTracking().SingleAsync();
        Assert.Equal("SHIFT-B", stored.SerialNumber);
        Assert.Equal(1, stored.TotalNum);
    }

    [Fact]
    public async Task RecordWithSameShift_DoesNotProduceSeparateWrite()
    {
        await SeedShiftAsync("SHIFT-A");
        _counters.Reset();
        _transactions.Reset();

        var stats = await _repo.RecordTestResultAndUpdateStatsAsync(
            Record("TX-002", "NG"), "SHIFT-A");

        Assert.Equal("SHIFT-A", stats.SerialNumber);
        Assert.Equal(1, stats.TotalNum);
        Assert.Equal(1, stats.NgNum);
        // 合并为单次 SaveChanges/单次事务：班次号未变化时没有独立的班次保存。
        Assert.Equal(1, _counters.SaveChangesCalls);
        Assert.Equal(1, _transactions.Committed);
    }

    [Fact]
    public async Task DuplicateRecId_DoesNotDoubleCountOrOverwriteShift()
    {
        var record = Record("TX-003", "OK");
        await _repo.RecordTestResultAndUpdateStatsAsync(record, "SHIFT-A");
        _counters.Reset();
        _transactions.Reset();

        var duplicate = await _repo.RecordTestResultAndUpdateStatsAsync(record, "SHIFT-B");

        Assert.Equal(1, duplicate.TotalNum);
        Assert.Equal(1, duplicate.OkNum);
        Assert.Equal("SHIFT-A", duplicate.SerialNumber);
        Assert.Equal(0, _counters.SaveChangesCalls);
        Assert.Equal(0, _transactions.Committed);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TestRecords.CountAsync(x => x.RecId == record.RecId));
        var stored = await db.ShiftStatistics.AsNoTracking().SingleAsync();
        Assert.Equal(1, stored.TotalNum);
        Assert.Equal("SHIFT-A", stored.SerialNumber);
    }

    [Fact]
    public async Task BackfillOldRecord_DoesNotOverwriteCurrentShift()
    {
        await _repo.SaveShiftSerialNumberAsync("CURRENT-SHIFT");

        var stats = await _repo.RecordTestResultAndUpdateStatsAsync(new TestRecord
        {
            RecId = "OLD-001",
            Sn = "SN-OLD",
            ModelName = "C3003-B3",
            TestValue = "OK",
            AddTime = DateTime.Now.AddHours(-8)
        });

        Assert.Equal("CURRENT-SHIFT", stats.SerialNumber);
        Assert.Equal(1, stats.TotalNum);
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal("CURRENT-SHIFT", (await db.ShiftStatistics.AsNoTracking().SingleAsync()).SerialNumber);
    }

    private async Task SeedShiftAsync(string serialNumber)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var stats = await db.ShiftStatistics.FirstOrDefaultAsync();
        if (stats == null)
            db.ShiftStatistics.Add(new ShiftStatistics { SerialNumber = serialNumber });
        else
            stats.SerialNumber = serialNumber;
        await db.SaveChangesAsync();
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

    private sealed class WriteCounters : SaveChangesInterceptor
    {
        private int _saveChangesCalls;

        public int SaveChangesCalls => Volatile.Read(ref _saveChangesCalls);

        public void Reset() => Interlocked.Exchange(ref _saveChangesCalls, 0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _saveChangesCalls);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _saveChangesCalls);
            return base.SavingChanges(eventData, result);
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

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
        {
            Interlocked.Increment(ref _committed);
            base.TransactionCommitted(transaction, eventData);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
