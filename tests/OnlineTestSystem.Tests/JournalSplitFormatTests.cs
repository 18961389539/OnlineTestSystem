using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// Journal 目录布局（manifest/result/raw）与流式序列化验收：
/// 文件完整性与阶段崩溃状态区分、损坏检测、大样本收尾内存分配基准。
/// </summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class JournalSplitFormatTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_jsplit_{Guid.NewGuid():N}");

    public JournalSplitFormatTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public async Task StreamingJournal_WritesSplitFilesWithoutNestedJsonEscaping()
    {
        string journalDir = Path.Combine(_tempDir, "journal");
        var journal = new TestRunJournal(journalDir);
        string recId = TestRecordId.Create();
        var record = NewRecord(recId);
        var runData = BuildRunData(recId, samples: 25);

        await journal.BeginAsync(new TestRunJournalEntry
        {
            RecId = recId, ModelName = record.ModelName, Sn = record.Sn, TotalSteps = 2
        });
        await journal.MarkResultPendingAsync(record, runData);

        string entryDir = journal.GetEntryDirectory(recId);
        string manifestPath = JournalFileStore.ManifestPath(entryDir);
        string resultPath = JournalFileStore.ResultPath(entryDir);
        string rawPath = JournalFileStore.RawPath(entryDir);
        Assert.True(File.Exists(manifestPath));
        Assert.True(File.Exists(resultPath));
        Assert.True(File.Exists(rawPath));

        TestRunJournalEntry? manifest = JournalFileStore.TryReadManifest(entryDir);
        Assert.NotNull(manifest);
        Assert.Equal(TestRunJournalState.ResultPending, manifest!.State);
        Assert.Equal(JournalFileStore.CurrentFileVersion, manifest.FileVersion);
        Assert.Null(manifest.ResultJson);
        Assert.Null(manifest.RawRunDataJson);
        Assert.Equal(new FileInfo(resultPath).Length, manifest.ResultBytes);
        Assert.Equal(new FileInfo(rawPath).Length, manifest.RawBytes);
        Assert.False(string.IsNullOrWhiteSpace(manifest.ResultSha256));
        Assert.False(string.IsNullOrWhiteSpace(manifest.RawSha256));

        // raw.json 是独立文件，不再是 manifest 里的转义字符串。
        string rawText = await File.ReadAllTextAsync(rawPath);
        Assert.DoesNotContain("\\\"Samples\\\"", rawText);
        Assert.Contains("\"Samples\"", rawText);
        string manifestText = await File.ReadAllTextAsync(manifestPath);
        Assert.DoesNotContain("\"RawRunDataJson\"", manifestText);
        Assert.DoesNotContain("\"ResultJson\"", manifestText);

        // 模拟重启：新实例从目录布局完整恢复元数据/主记录/原始数据。
        var restarted = new TestRunJournal(journalDir);
        TestRunJournalEntry entry = Assert.Single(restarted.GetUnfinished());
        Assert.Equal(TestRunJournalState.ResultPending, entry.State);
        Assert.Equal(recId, entry.RecId);

        TestRecord? restoredRecord = await restarted.ReadResultAsync(recId);
        Assert.NotNull(restoredRecord);
        Assert.Equal(record.Sn, restoredRecord!.Sn);
        TestRunData? restoredRaw = await restarted.ReadRawRunDataAsync(recId);
        Assert.NotNull(restoredRaw);
        Assert.Equal(recId, restoredRaw!.Run.RecId);
        Assert.Equal(25, restoredRaw.Samples.Count);
    }

    [Fact]
    public async Task CrashAfterRawOrResultBeforeManifest_IsStillRunningNotResultPending()
    {
        string journalDir = Path.Combine(_tempDir, "journal_crash_running");
        string recId = TestRecordId.Create();
        var journal = new TestRunJournal(journalDir);
        await journal.BeginAsync(new TestRunJournalEntry
        {
            RecId = recId, ModelName = "M", Sn = "SN-CRASH"
        });

        // 模拟 raw.json/result.json 已写出但 manifest 尚未提交 ResultPending 时崩溃。
        string entryDir = journal.GetEntryDirectory(recId);
        await File.WriteAllTextAsync(JournalFileStore.RawPath(entryDir),
            "{\"Run\":{\"RecId\":\"" + recId + "\"},\"Samples\":[]}");
        await File.WriteAllTextAsync(JournalFileStore.ResultPath(entryDir), "{}");

        var restarted = new TestRunJournal(journalDir);
        TestRunJournalEntry entry = Assert.Single(restarted.GetUnfinished());
        Assert.Equal(TestRunJournalState.Running, entry.State);
        TestRunJournalEntry? manifest = JournalFileStore.TryReadManifest(entryDir);
        Assert.Equal(TestRunJournalState.Running, manifest!.State);
    }

    [Fact]
    public async Task ResultPendingManifest_OnlyCommittedAfterRawAndResultComplete()
    {
        string journalDir = Path.Combine(_tempDir, "journal_write_fail");
        string recId = TestRecordId.Create();
        var journal = new TestRunJournal(journalDir);
        await journal.BeginAsync(new TestRunJournalEntry { RecId = recId, ModelName = "M", Sn = "S" });

        // 用同名目录占住 raw.json 目标路径，模拟写入阶段异常。
        Directory.CreateDirectory(JournalFileStore.RawPath(journal.GetEntryDirectory(recId)));
        await Assert.ThrowsAnyAsync<Exception>(
            () => journal.MarkResultPendingAsync(NewRecord(recId), BuildRunData(recId, 2)));

        TestRunJournalEntry? manifest = JournalFileStore.TryReadManifest(journal.GetEntryDirectory(recId));
        Assert.NotNull(manifest);
        Assert.Equal(TestRunJournalState.Running, manifest!.State);
        var restarted = new TestRunJournal(journalDir);
        Assert.Equal(TestRunJournalState.Running, Assert.Single(restarted.GetUnfinished()).State);
    }

    [Fact]
    public async Task Recovery_DistinguishesRunningPendingAndCompletedStages()
    {
        string journalDir = Path.Combine(_tempDir, "journal_stages");
        var journal = new TestRunJournal(journalDir);

        // 1) Running（测量未完成）
        string runningId = "STAGE-RUNNING";
        await journal.BeginAsync(new TestRunJournalEntry { RecId = runningId, ModelName = "M", Sn = "SN-RUN" });

        // 2) ResultPending（待补存）→ 恢复后应保存原始数据与主记录并清理 Journal
        string pendingId = "STAGE-PENDING";
        var pendingRecord = NewRecord(pendingId);
        await journal.BeginAsync(new TestRunJournalEntry { RecId = pendingId, ModelName = "M", Sn = pendingRecord.Sn });
        await journal.MarkResultPendingAsync(pendingRecord, BuildRunData(pendingId, 3));

        // 3) Completed（已完成）目录被清理
        string doneId = "STAGE-DONE";
        await journal.BeginAsync(new TestRunJournalEntry { RecId = doneId, ModelName = "M", Sn = "SN-DONE" });
        await journal.MarkResultPendingAsync(NewRecord(doneId), BuildRunData(doneId, 1));
        await journal.MarkCompletedAsync(doneId);
        Assert.False(Directory.Exists(journal.GetEntryDirectory(doneId)));

        var restarted = new TestRunJournal(journalDir);
        IReadOnlyList<TestRunJournalEntry> unfinished = restarted.GetUnfinished();
        Assert.Equal(runningId, unfinished.Single(x => x.State == TestRunJournalState.Running).RecId);
        Assert.Equal(pendingId, unfinished.Single(x => x.State == TestRunJournalState.ResultPending).RecId);
        Assert.DoesNotContain(unfinished, x => x.RecId == doneId);

        var stack = CreateRecoveryStack(journalDir, "stages.db");
        ResultRecoveryReport report = await stack.Recovery.RecoverAsync();

        Assert.Null(report.Error);
        Assert.Contains(report.IncompleteTests, x => x.RecId == runningId);
        Assert.Equal(1, report.JournalRecordsRecovered);
        // ResultPending 恢复后原始数据与主记录都落库，Journal 已清理；Running 保留待人工确认。
        Assert.True(Directory.Exists(restarted.GetEntryDirectory(runningId)));
        Assert.False(Directory.Exists(restarted.GetEntryDirectory(pendingId)));
        await using var check = stack.Factory.CreateDbContext();
        Assert.NotNull(await check.TestRuns.AsNoTracking().FirstOrDefaultAsync(x => x.RecId == pendingId));
        Assert.NotNull(await check.TestRecords.AsNoTracking().FirstOrDefaultAsync(x => x.RecId == pendingId));
        Assert.Null(await check.TestRecords.AsNoTracking().FirstOrDefaultAsync(x => x.RecId == runningId));
    }

    [Fact]
    public async Task Recovery_DetectsTruncatedRawFile_DoesNotReportSuccess()
    {
        string journalDir = Path.Combine(_tempDir, "journal_truncated");
        string recId = "STAGE-TRUNC";
        var journal = new TestRunJournal(journalDir);
        await journal.BeginAsync(new TestRunJournalEntry { RecId = recId, ModelName = "M", Sn = "SN-T" });
        await journal.MarkResultPendingAsync(NewRecord(recId), BuildRunData(recId, 5));

        string rawPath = JournalFileStore.RawPath(journal.GetEntryDirectory(recId));
        string raw = await File.ReadAllTextAsync(rawPath);
        await File.WriteAllTextAsync(rawPath, raw[..(raw.Length / 2)]); // 截断损坏

        var stack = CreateRecoveryStack(journalDir, "truncated.db");
        ResultRecoveryReport report = await stack.Recovery.RecoverAsync();

        Assert.NotNull(report.Error);
        Assert.Contains("raw", report.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mismatch", report.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(report.ResultPendingTests, x => x.RecId == recId);
        Assert.True(Directory.Exists(journal.GetEntryDirectory(recId)));
        await using var check = stack.Factory.CreateDbContext();
        Assert.Equal(0, await check.TestRecords.CountAsync());
        Assert.Equal(0, await check.TestRuns.CountAsync());
    }

    [Fact]
    public async Task StreamingTail_AllocatesAtLeast40PercentLessThanLegacyNestedJson()
    {
        // 先预热 JIT/序列化器。
        _ = JsonSerializer.Serialize(BuildRunData("WARM", 2), TestRunArchiveStore.JsonOptions);
        TestRunData warm = BuildRunData("WARM-NEW", 2);
        var warmJournal = new TestRunJournal(Path.Combine(_tempDir, "warm"));
        await warmJournal.BeginAsync(new TestRunJournalEntry { RecId = "WARM-NEW", ModelName = "M", Sn = "W" });
        await warmJournal.MarkResultPendingAsync(NewRecord("WARM-NEW"), warm);

        const int samples = 3000;
        string recId = "BENCH-" + Guid.NewGuid().ToString("N")[..8];
        TestRecord record = NewRecord(recId);
        TestRunData runData = BuildRunData(recId, samples);

        string legacyDir = Path.Combine(_tempDir, "bench_legacy");
        Directory.CreateDirectory(legacyDir);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long legacyBefore = GC.GetTotalAllocatedBytes(precise: true);
        string rawJson = JsonSerializer.Serialize(runData, TestRunArchiveStore.JsonOptions);
        var legacyEntry = new TestRunJournalEntry
        {
            RecId = recId,
            ModelName = record.ModelName,
            Sn = record.Sn,
            State = TestRunJournalState.ResultPending,
            ResultJson = JsonSerializer.Serialize(record, TestRunJournal.SerializerOptions),
            RawRunDataJson = rawJson,
            UpdatedAt = DateTime.Now
        };
        string legacyText = JsonSerializer.Serialize(legacyEntry, TestRunJournal.SerializerOptions);
        await File.WriteAllTextAsync(
            Path.Combine(legacyDir, recId + ".journal.json"), legacyText, new UTF8Encoding(false));
        long legacyAllocated = GC.GetTotalAllocatedBytes(precise: true) - legacyBefore;

        string newDir = Path.Combine(_tempDir, "bench_new");
        var journal = new TestRunJournal(newDir);
        await journal.BeginAsync(new TestRunJournalEntry { RecId = recId, ModelName = record.ModelName, Sn = record.Sn });
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long newBefore = GC.GetTotalAllocatedBytes(precise: true);
        await journal.MarkResultPendingAsync(record, runData);
        long newAllocated = GC.GetTotalAllocatedBytes(precise: true) - newBefore;

        double reduction = 1.0 - (double)newAllocated / legacyAllocated;
        Assert.True(reduction >= 0.40,
            $"Streaming tail allocation reduction {reduction:P1} < 40% " +
            $"(new={newAllocated / 1024.0 / 1024.0:F2} MB, legacy={legacyAllocated / 1024.0 / 1024.0:F2} MB, samples={samples})");
    }

    private RecoveryStack CreateRecoveryStack(string journalDir, string dbFileName)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, dbFileName)}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            db.Database.EnsureCreated();
        var repo = new OnlineTestRepository(factory);
        var journal = new TestRunJournal(journalDir);
        var recovery = new ResultRecoveryService(
            factory, repo,
            new PendingResultStore(Path.Combine(_tempDir, "pending_" + dbFileName)),
            journal,
            new TestRunArchiveStore(Path.Combine(_tempDir, "archives_" + dbFileName)));
        return new RecoveryStack(factory, recovery);
    }

    private static TestRecord NewRecord(string recId) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = "C3003-B3",
        TestQ = 42.5,
        TestValue = "OK",
        AddTime = DateTime.Now
    };

    private static TestRunData BuildRunData(string recId, int samples)
    {
        var started = new DateTime(2026, 12, 30, 9, 0, 0);
        var data = new TestRunData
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
                EndedAt = started.AddSeconds(samples * 0.025),
                DurationMs = (long)(samples * 25),
                StepCount = 1,
                SampleCount = samples
            },
            Steps =
            {
                new TestStepRecord
                {
                    Step = "OPEN",
                    StepOrder = 1,
                    StartedAt = started,
                    EndedAt = started.AddSeconds(samples * 0.025),
                    DurationMs = (long)(samples * 25),
                    SampleCount = samples
                }
            }
        };
        for (int i = 0; i < samples; i++)
        {
            data.Samples.Add(new TestSample
            {
                RunRecId = recId,
                Step = "OPEN",
                Sequence = i + 1,
                Stage = i % 3 == 0 ? "Stability" : "Formal",
                ElapsedMs = i * 25L,
                VoltageV = 220.1,
                CurrentA = 3.45,
                PowerW = 600 + (i % 100),
                FrequencyHz = 50,
                RawPressureKpa = 101.3,
                VacuumKpa = 10.2,
                FlowLps = 25.5,
                InletPowerW = 650,
                InletEfficiencyPct = 60,
                AmbientTempC = 20,
                AmbientHumidityRh = 60,
                AmbientPressureKpa = 101.3,
                Quality = "Ok",
                ProcessedPowerW = 600 + (i % 100),
                SampledAt = started.AddMilliseconds(i * 25)
            });
        }
        return data;
    }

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

    private sealed record RecoveryStack(TestDbFactory Factory, ResultRecoveryService Recovery);

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
