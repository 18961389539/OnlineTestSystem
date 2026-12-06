using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>测试结果补存队列：跨重启保留、重放去重、数据库仍不可写时保留文件。</summary>
public class PendingTestRecordTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public PendingTestRecordTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_pending_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "pending.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public void TestRecordId_IsUniqueAndFitsPrimaryKey()
    {
        var ids = Enumerable.Range(0, 2000).Select(_ => TestRecordId.Create()).ToList();

        Assert.All(ids, id => Assert.Equal(20, id.Length));
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task RecordSave_IsIdempotentForSameRecId()
    {
        var record = Record("R-001", "OK");

        var first = await _repo.RecordTestResultAndUpdateStatsAsync(record);
        var second = await _repo.RecordTestResultAndUpdateStatsAsync(record);

        Assert.Equal(1, first.TotalNum);
        Assert.Equal(1, second.TotalNum);
        Assert.Equal(1, second.OkNum);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TestRecords.CountAsync());
        Assert.Equal(1, await db.TestRecords.CountAsync(x => x.RecId == "R-001"));
    }

    [Fact]
    public async Task Queue_SurvivesRestartAndReplaysWithoutDuplicates()
    {
        string directory = Path.Combine(_tempDir, "queue");
        var beforeRestart = new PendingTestRecordStore(directory);
        await beforeRestart.EnqueueAsync(Record("Q-001", "OK"));
        await beforeRestart.EnqueueAsync(Record("Q-002", "NG"));
        Assert.Equal(2, beforeRestart.Count());

        // 新实例模拟进程重启后从磁盘恢复队列
        var afterRestart = new PendingTestRecordStore(directory);
        var result = await afterRestart.ReplayAsync(r => _repo.RecordTestResultAndUpdateStatsAsync(r));

        Assert.Equal(2, result.Saved);
        Assert.Equal(0, result.Remaining);
        Assert.Null(result.Error);
        Assert.Equal(0, afterRestart.Count());

        var replayAgain = await afterRestart.ReplayAsync(r => _repo.RecordTestResultAndUpdateStatsAsync(r));
        Assert.Equal(0, replayAgain.Saved);

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(2, await db.TestRecords.CountAsync());
        var stats = await db.ShiftStatistics.SingleAsync();
        Assert.Equal(2, stats.TotalNum);
        Assert.Equal(1, stats.OkNum);
        Assert.Equal(1, stats.NgNum);
    }

    [Fact]
    public async Task Queue_KeepsFilesWhenDatabaseIsStillUnavailable()
    {
        string directory = Path.Combine(_tempDir, "queue_fail");
        var store = new PendingTestRecordStore(directory);
        await store.EnqueueAsync(Record("F-001", "OK"));

        var failed = await store.ReplayAsync(_ => throw new InvalidOperationException("database is locked"));

        Assert.Equal(0, failed.Saved);
        Assert.Equal(1, failed.Remaining);
        Assert.NotNull(failed.Error);
        Assert.Equal(1, store.Count());

        // 数据库恢复后，同一个文件仍可补存
        var recovered = await store.ReplayAsync(r => _repo.RecordTestResultAndUpdateStatsAsync(r));
        Assert.Equal(1, recovered.Saved);
        Assert.Equal(0, store.Count());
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
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
