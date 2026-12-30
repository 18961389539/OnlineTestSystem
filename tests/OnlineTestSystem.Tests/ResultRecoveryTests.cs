using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 断电恢复验收：成功后崩溃不重复写、连续补存 10 次只有一条、数据库不可用保留 Journal。
/// </summary>
public class ResultRecoveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ots_recovery_{Guid.NewGuid():N}");
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public ResultRecoveryTests()
    {
        Directory.CreateDirectory(_directory);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_directory, "recovery.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task JournalResultPending_WhenDatabaseAlreadyHasRecord_DoesNotDuplicate()
    {
        var record = Record("R-CRASH-1", "OK");
        await _repo.RecordTestResultAndUpdateStatsAsync(record);

        var journal = new TestRunJournal(Path.Combine(_directory, "journal"));
        await journal.BeginAsync(new TestRunJournalEntry
        {
            RecId = record.RecId,
            ModelName = record.ModelName,
            Sn = record.Sn,
            TotalSteps = 3
        });
        await journal.MarkResultPendingAsync(record);

        Assert.Single(journal.GetUnfinished());
        var service = new ResultRecoveryService(
            _factory, _repo, new PendingResultStore(Path.Combine(_directory, "pending")), journal);
        var report = await service.RecoverAsync();

        Assert.True(report.Error == null, report.Error);
        Assert.Equal(1, report.JournalAlreadyPersisted);
        Assert.Empty(report.ResultPendingTests);
        Assert.Equal(1, await CountRecordsAsync());
        Assert.Equal(1, await CountRecordsAsync(record.RecId));
    }

    [Fact]
    public async Task JournalResultPending_WhenDatabaseUnavailable_KeepsJournalForNextStart()
    {
        var record = Record("R-OFFLINE-1", "NG");
        var journal = new TestRunJournal(Path.Combine(_directory, "journal"));
        await journal.BeginAsync(new TestRunJournalEntry
        {
            RecId = record.RecId,
            ModelName = record.ModelName,
            Sn = record.Sn
        });
        await journal.MarkResultPendingAsync(record);

        var failingFactory = new FailingDbFactory();
        var failingRepo = new OnlineTestRepository(failingFactory);
        var service = new ResultRecoveryService(
            failingFactory, failingRepo, new PendingResultStore(Path.Combine(_directory, "pending")), journal);

        var report = await service.RecoverAsync();

        Assert.NotNull(report.Error);
        Assert.Single(report.ResultPendingTests);
        Assert.Single(journal.GetUnfinished());
        // 下次启动应仍能读到这份 ResultPending 快照。
        var afterRestart = new TestRunJournal(Path.Combine(_directory, "journal"));
        Assert.Single(afterRestart.GetUnfinished());
    }

    [Fact]
    public async Task PendingReplay_TenTimes_WritesExactlyOneRecord()
    {
        var record = Record("R-TEN-1", "OK");
        var pending = new PendingResultStore(Path.Combine(_directory, "pending"));
        await pending.EnqueueAsync(record);

        int firstSaved = 0;
        for (int i = 0; i < 10; i++)
        {
            var result = await pending.ReplayAsync(
                r => _repo.RecordTestResultAndUpdateStatsAsync(r));
            Assert.Equal(0, result.Remaining);
            if (i == 0) firstSaved = result.Saved;
        }

        Assert.Equal(1, firstSaved);
        Assert.Equal(1, await CountRecordsAsync());
        Assert.Equal(1, await CountRecordsAsync(record.RecId));
        var stats = await _repo.GetShiftStatisticsAsync();
        Assert.Equal(1, stats.TotalNum);
        Assert.Equal(1, stats.OkNum);
    }

    [Fact]
    public async Task PendingStore_RetainsFileWhenDatabaseStillUnavailable()
    {
        var record = Record("R-KEEP-1", "OK");
        var pending = new PendingResultStore(Path.Combine(_directory, "pending"));
        await pending.EnqueueAsync(record);

        var result = await pending.ReplayAsync(_ => throw new InvalidOperationException("database is locked"));

        Assert.Equal(0, result.Saved);
        Assert.Equal(1, result.Remaining);
        Assert.NotNull(result.Error);
        Assert.Equal(1, pending.Count());
    }

    [Fact]
    public async Task JournalResultPending_WithRawRunData_RestoresArchiveAndSamples()
    {
        var record = Record("R-RAW-1", "OK");
        await _repo.RecordTestResultAndUpdateStatsAsync(record);

        var data = BuildRunData(record.RecId);
        string rawJson = System.Text.Json.JsonSerializer.Serialize(data, TestRunArchiveStore.JsonOptions);
        string archiveDir = Path.Combine(_directory, "archives");
        var journal = new TestRunJournal(Path.Combine(_directory, "journal"));
        await journal.BeginAsync(new TestRunJournalEntry
        {
            RecId = record.RecId,
            ModelName = record.ModelName,
            Sn = record.Sn,
            TotalSteps = 1
        });
        await journal.MarkResultPendingAsync(record, rawJson);

        var archive = new TestRunArchiveStore(archiveDir);
        var service = new ResultRecoveryService(
            _factory, _repo, new PendingResultStore(Path.Combine(_directory, "pending")), journal, archive);
        var report = await service.RecoverAsync();

        Assert.True(report.Error == null, report.Error);
        Assert.Equal(1, report.JournalAlreadyPersisted);
        Assert.Empty(journal.GetUnfinished());

        var restored = await _repo.GetTestRunDataAsync(record.RecId);
        Assert.NotNull(restored);
        Assert.Equal(2, restored!.Samples.Count);
        Assert.Single(restored.Steps);
        Assert.False(string.IsNullOrWhiteSpace(restored.Run.ArchivePath));
        Assert.True(File.Exists(Path.Combine(archiveDir, restored.Run.ArchivePath)));
        var roundTrip = await archive.LoadAsync(restored.Run.ArchivePath);
        Assert.NotNull(roundTrip);
        Assert.Equal(2, roundTrip!.Samples.Count);

        // 再次启动恢复：原始数据已落盘，不得重复写入或报错。
        var second = await new ResultRecoveryService(
            _factory, _repo, new PendingResultStore(Path.Combine(_directory, "pending")), journal, archive)
            .RecoverAsync();
        Assert.True(second.Error == null, second.Error);
    }

    private static TestRunData BuildRunData(string recId)
    {
        var started = new DateTime(2026, 12, 30, 10, 0, 0);
        return new TestRunData
        {
            Run = new TestRun
            {
                RecId = recId,
                Sn = "SN-" + recId,
                ModelName = "C3003-B3",
                LineNum = 1,
                TestValue = "OK",
                Standard = "CN",
                StartedAt = started,
                EndedAt = started.AddSeconds(3),
                DurationMs = 3000,
                StepCount = 1,
                SampleCount = 2
            },
            Steps = new List<TestStepRecord>
            {
                new()
                {
                    Step = TestSteps.Open, StepOrder = 1, StartedAt = started,
                    EndedAt = started.AddSeconds(3), DurationMs = 3000, SampleCount = 2
                }
            },
            Samples = new List<TestSample>
            {
                new()
                {
                    Step = TestSteps.Open, Stage = "Stability", Sequence = 1, ElapsedMs = 200,
                    VoltageV = 220, CurrentA = 3.4, PowerW = 690, VacuumKpa = 10, Quality = "Ok",
                    SampledAt = started
                },
                new()
                {
                    Step = TestSteps.Open, Stage = "Formal", Sequence = 1, ElapsedMs = 1500,
                    VoltageV = 220, CurrentA = 3.4, PowerW = 690, VacuumKpa = 10, Quality = "Ok",
                    SampledAt = started.AddSeconds(1)
                }
            },
            Events = new List<TestEvent>
            {
                new()
                {
                    Step = TestSteps.Open, ElapsedMs = 100, Category = "DeviceAction",
                    Action = "IOChannel", Detail = "Y3=ON", OccurredAt = started
                }
            }
        };
    }

    private async Task<int> CountRecordsAsync(string? recId = null)
    {
        await using var db = await _factory.CreateDbContextAsync();
        return recId == null
            ? await db.TestRecords.CountAsync()
            : await db.TestRecords.CountAsync(x => x.RecId == recId);
    }

    private static TestRecord Record(string recId, string result) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = "C3003-B3",
        TestQ = 42,
        TestValue = result,
        AddTime = DateTime.Now
    };

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class FailingDbFactory : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => throw new InvalidOperationException("database is offline");

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => throw new InvalidOperationException("database is offline");
    }
}