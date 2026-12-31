using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 原始数据有界队列验收：容量/溢出磁盘待处理、模拟后台 5/30/60 秒延迟、磁盘恢复自动继续、
/// 重启恢复剩余任务、关闭识别未完成任务、Journal 失败兜底 spool 与明确保存异常提示。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class RawDataBoundedQueueTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_rawqueue_{Guid.NewGuid():N}");

    public RawDataBoundedQueueTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(30)]
    [InlineData(60)]
    public async Task BoundedQueue_WithSimulatedBackgroundDelay_SpillsToDiskAndDrainsWithoutLoss(int delaySeconds)
    {
        // 阻塞 worker gate 等价模拟后台写入延迟 5/30/60 秒；按 1:100 压缩等待时间以保持测试快速。
        string spool = Path.Combine(_tempDir, $"spool_{delaySeconds}");
        string rawDir = Path.Combine(_tempDir, $"raw_{delaySeconds}");
        Directory.CreateDirectory(rawDir);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int first = 1;
        var processed = new ConcurrentBag<string>();
        var logs = new ConcurrentBag<string>();

        await using var queue = new TestRunRawDataQueue(
            async (job, ct) =>
            {
                if (Interlocked.Exchange(ref first, 0) == 1) started.TrySetResult();
                await gate.Task.WaitAsync(ct);
                processed.Add(job.RecId);
            },
            message => logs.Add(message),
            spoolDirectory: spool,
            shutdownGrace: TimeSpan.FromSeconds(1));

        var jobs = Enumerable.Range(0, 40).Select(i => NewJob(rawDir, $"JOB-{delaySeconds}-{i:D3}")).ToList();
        foreach (RawDataJob job in jobs)
            Assert.True(queue.TryEnqueue(job));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);

        Assert.Equal(40, queue.PendingCount);
        Assert.True(queue.PendingCount <= 1 + queue.Capacity + queue.SpilledJobCount,
            $"pending={queue.PendingCount} exceeds bounded in-memory capacity + disk spill");
        Assert.True(queue.InMemoryQueuedCount <= queue.Capacity,
            $"in-memory queued={queue.InMemoryQueuedCount} > capacity={queue.Capacity}");
        Assert.True(queue.SpilledTotal >= jobs.Count - 1 - queue.Capacity,
            $"spilled={queue.SpilledTotal} should cover jobs beyond worker + channel capacity");
        Assert.True(queue.SpilledJobCount > 0);
        Assert.Equal(RawDataBacklogLevel.Full, queue.BacklogLevel);
        Assert.True(queue.ShouldDeferNonEssentialTasks);
        Assert.Contains(logs, x => x.Contains("performance warning", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logs, x => x.Contains("non-essential statistics", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(logs, x => x.Contains("capacity", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(40, queue.MaxBacklog);

        // 按 1:100 压缩模拟延迟时长后恢复：后台自动继续，所有任务完整处理，磁盘待处理清空。
        await Task.Delay(Math.Max(1, delaySeconds * 10));
        gate.SetResult();
        await queue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(40, processed.Count);
        Assert.Equal(40, processed.Distinct().Count());
        Assert.Equal(0, queue.PendingCount);
        Assert.Equal(0, queue.SpilledJobCount);
        Assert.Equal(40, queue.CompletedCount);
    }

    [Fact]
    public async Task Queue_TransientWorkerFailure_RetriesThenContinuesAfterRecovery()
    {
        string spool = Path.Combine(_tempDir, "spool_retry");
        string rawDir = Path.Combine(_tempDir, "raw_retry");
        Directory.CreateDirectory(rawDir);
        int attempts = 0;
        await using var queue = new TestRunRawDataQueue(
            async (job, ct) =>
            {
                int current = Interlocked.Increment(ref attempts);
                await Task.Yield();
                if (current < 3) throw new IOException("simulated disk unavailable");
            },
            spoolDirectory: spool);

        RawDataJob job = NewJob(rawDir, "JOB-RETRY");
        Assert.True(queue.TryEnqueue(job));
        await queue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, attempts);
        Assert.Equal(1, queue.CompletedCount);
        Assert.Equal(0, queue.PendingCount);
        Assert.True(File.Exists(job.JournalPath));
    }

    [Fact]
    public async Task Queue_Restart_RestoresSpilledAndQueuedJobs_AndReportsUnfinishedOnShutdown()
    {
        string spool = Path.Combine(_tempDir, "spool_restart");
        string rawDir = Path.Combine(_tempDir, "raw_restart");
        Directory.CreateDirectory(rawDir);

        var jobs = Enumerable.Range(0, 6).Select(i => NewJob(rawDir, $"JOB-RESTART-{i}")).ToList();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int first = 1;

        var firstQueue = new TestRunRawDataQueue(
            async (job, ct) =>
            {
                if (Interlocked.Exchange(ref first, 0) == 1) started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
            spoolDirectory: spool,
            capacity: 2,
            shutdownGrace: TimeSpan.FromMilliseconds(120));

        foreach (RawDataJob job in jobs)
            Assert.True(firstQueue.TryEnqueue(job));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50); // 让队列填满并产生磁盘溢出

        await firstQueue.DisposeAsync();

        // 已接收的任务在关闭时可被识别（active + 内存队列 + 磁盘待处理）。
        Assert.Equal(jobs.Count, firstQueue.UnfinishedJobs.Count);
        Assert.Equal(
            jobs.Select(x => x.RecId).OrderBy(x => x, StringComparer.Ordinal),
            firstQueue.UnfinishedJobs.Select(x => x.RecId).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(jobs.Count, Directory.EnumerateFiles(spool, "*.job.json").Count());

        // 重启：新队列扫描磁盘待处理并自动继续保存全部剩余任务。
        var processed = new ConcurrentBag<string>();
        await using var secondQueue = new TestRunRawDataQueue(
            (job, ct) =>
            {
                processed.Add(job.RecId);
                return Task.CompletedTask;
            },
            spoolDirectory: spool);
        await secondQueue.DrainAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(jobs.Count, processed.Count);
        Assert.Equal(jobs.Count, processed.Distinct().Count());
        Assert.Empty(Directory.EnumerateFiles(spool, "*.job.json"));
        Assert.Equal(0, secondQueue.PendingCount);
    }

    [Fact]
    public async Task Engine_QueueTransfersOnlyPersistedJobPath_AndCleansJournalAfterSuccess()
    {
        await using var hw = new HardwareManager();
        var model = BuildModel();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var journal = new TestRunJournal(Path.Combine(_tempDir, "journal"));
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(Path.Combine(_tempDir, "archives")),
            RawDataSpool = new RawDataSpoolStore(Path.Combine(_tempDir, "spool_engine")),
            Journal = journal
        };
        engine.UpdateConfiguration(model, FormalSettings(),
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        engine.TestCompletedAsync += _ => Task.CompletedTask;

        var handlerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TestRunData? handlerData = null;
        engine.TestRunCompletedAsync += async data =>
        {
            handlerData = data;
            handlerStarted.TrySetResult();
            await releaseHandler.Task;
        };

        TestRecord? record;
        try
        {
            record = await engine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3),
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(record);
            await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 后台任务只持有 RawDataJob：路径指向已可靠落盘的 Journal raw.json，完整数据在流式文件里。
            IReadOnlyList<RawDataJob> pending = engine.GetPendingRawDataJobs();
            RawDataJob job = Assert.Single(pending);
            Assert.Equal(record!.RecId, job.RecId);
            Assert.Equal(journal.GetEntryPath(record.RecId), job.JournalPath);
            Assert.Equal("raw.json", Path.GetFileName(job.JournalPath));
            TestRunJournalEntry? manifest = JournalFileStore.TryReadManifest(journal.GetEntryDirectory(record.RecId));
            Assert.NotNull(manifest);
            Assert.Equal(TestRunJournalState.ResultPending, manifest!.State);
            TestRunData? persisted = await JournalFileStore.ReadRawDataAsync(job.JournalPath);
            Assert.NotNull(persisted);
            Assert.Equal(record.RecId, persisted!.Run.RecId);
            Assert.NotNull(manifest.ResultSha256);
            Assert.NotNull(manifest.RawSha256);
        }
        finally
        {
            releaseHandler.TrySetResult();
        }

        await engine.FlushRawDataAsync();
        Assert.NotNull(handlerData);
        Assert.NotEmpty(handlerData!.Samples);
        Assert.Equal(engine.LastTestRunData!.Samples.Count, handlerData.Samples.Count);
        Assert.False(string.IsNullOrWhiteSpace(engine.LastTestRunData.Run.ArchivePath));
        Assert.True(File.Exists(Path.Combine(_tempDir, "archives", engine.LastTestRunData.Run.ArchivePath)));
        Assert.Empty(journal.GetUnfinished());
        Assert.Equal(0, engine.PendingRawDataJobCount);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Engine_JournalWriteFailure_FallsBackToSpoolAndStillPersistsRawData()
    {
        await using var hw = new HardwareManager();
        var model = BuildModel();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        string spoolDir = Path.Combine(_tempDir, "spool_fallback");
        var journal = new FailingJournal(Path.Combine(_tempDir, "journal"));
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(Path.Combine(_tempDir, "archives_fallback")),
            RawDataSpool = new RawDataSpoolStore(spoolDir),
            Journal = journal
        };
        engine.UpdateConfiguration(model, FormalSettings(),
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        engine.TestCompletedAsync += _ => Task.CompletedTask;
        TestRunData? handlerData = null;
        engine.TestRunCompletedAsync += data =>
        {
            handlerData = data;
            return Task.CompletedTask;
        };
        string? warning = null;
        engine.RawDataPersistenceFailed += message => warning = message;

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);
        Assert.NotNull(record);
        await engine.FlushRawDataAsync();

        Assert.Null(warning);
        Assert.NotNull(handlerData);
        Assert.NotEmpty(handlerData!.Samples);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_tempDir, "archives_fallback")));
        Assert.True(!Directory.Exists(spoolDir) || Directory.GetFileSystemEntries(spoolDir).Length == 0);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task Engine_WhenJournalAndSpoolUnwritable_RaisesExplicitWarning_AndKeepsExistingReleasePolicy()
    {
        await using var hw = new HardwareManager();
        var model = BuildModel();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 用「已存在的普通文件」充当 spool 目录，使其必然无法写入。
        string unwritableSpool = Path.Combine(_tempDir, "spool_is_a_file");
        await File.WriteAllTextAsync(unwritableSpool, "x");
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            ArchiveStore = new TestRunArchiveStore(Path.Combine(_tempDir, "archives_unwritable")),
            RawDataSpool = new RawDataSpoolStore(unwritableSpool),
            Journal = new FailingJournal(Path.Combine(_tempDir, "journal_unwritable"))
        };
        engine.UpdateConfiguration(model, FormalSettings(),
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
        engine.TestCompletedAsync += _ => Task.CompletedTask;

        string? warning = null;
        engine.RawDataPersistenceFailed += message => warning = message;
        var logs = new ConcurrentBag<string>();
        engine.LogMessage += message => logs.Add(message);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.NotNull(warning);
        Assert.Contains("could not be persisted", warning, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(logs, x => x.Contains("could not be persisted", StringComparison.OrdinalIgnoreCase));
        // 现有放行策略：主记录已保存则仍按原规则放行（原始数据异常给出明确告警）。
        Assert.True(hw.MockState.GreenLightOn);
        await engine.DisposeAsync();
    }

    [Fact]
    public async Task ResultRecovery_RecoversRawDataFromSpool_WhenJournalEntryMissing()
    {
        string dbDir = Path.Combine(_tempDir, "spool_recovery_db");
        Directory.CreateDirectory(dbDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(dbDir, "recovery.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        await using (var db = factory.CreateDbContext())
            await db.Database.EnsureCreatedAsync();
        var repo = new OnlineTestRepository(factory);

        string journalDir = Path.Combine(_tempDir, "journal_recovery");
        string spoolDir = Path.Combine(_tempDir, "spool_recovery");
        var journal = new TestRunJournal(journalDir);
        var spool = new RawDataSpoolStore(spoolDir);
        var archive = new TestRunArchiveStore(Path.Combine(_tempDir, "archives_recovery"));
        var pending = new PendingResultStore(Path.Combine(_tempDir, "pending_recovery"));

        var record = new TestRecord
        {
            RecId = "SPOOL-001",
            Sn = "SN-SPOOL",
            ModelName = "RAW-MODEL",
            TestValue = "OK",
            AddTime = DateTime.Now
        };
        var runData = new TestRunData
        {
            Run = new TestRun
            {
                RecId = record.RecId,
                Sn = record.Sn,
                ModelName = record.ModelName,
                TestValue = record.TestValue,
                StartedAt = DateTime.Now.AddSeconds(-2),
                EndedAt = DateTime.Now
            },
            Samples =
            {
                new TestSample
                {
                    RunRecId = record.RecId,
                    Step = "OPEN",
                    Sequence = 1,
                    ElapsedMs = 10,
                    PowerW = 690,
                    SampledAt = DateTime.Now
                }
            }
        };
        string rawJson = JsonSerializer.Serialize(runData, TestRunArchiveStore.JsonOptions);
        string spoolPath = await spool.WriteRawEntryAsync(new TestRunJournalEntry
        {
            RecId = record.RecId,
            Sn = record.Sn,
            ModelName = record.ModelName,
            State = TestRunJournalState.ResultPending,
            ResultJson = JsonSerializer.Serialize(record, TestRunJournal.SerializerOptions),
            RawRunDataJson = rawJson,
            UpdatedAt = DateTime.Now
        });
        Assert.True(File.Exists(spoolPath));

        var recovery = new ResultRecoveryService(factory, repo, pending, journal, archive, spool);
        ResultRecoveryReport report = await recovery.RecoverAsync();

        Assert.Null(report.Error);
        Assert.False(File.Exists(spoolPath));
        await using var check = factory.CreateDbContext();
        Assert.Equal(1, await check.TestRecords.CountAsync(x => x.RecId == record.RecId));
        Assert.Equal(1, await check.TestRuns.CountAsync(x => x.RecId == record.RecId));
        Assert.Equal(1, await check.TestSamples.CountAsync(x => x.RunRecId == record.RecId));
    }

    private static RawDataJob NewJob(string rawDir, string recId)
    {
        string path = Path.Combine(rawDir, recId + ".journal.json");
        File.WriteAllText(path, "{}");
        return new RawDataJob(recId, path, DateTime.Now);
    }

    private static AppRuntimeSettings FormalSettings() => new()
    {
        UseMockHardware = false,
        EnablePowerSupply = true,
        EnableAcPowerSource = true
    };

    private static VacuumModelSetting BuildModel()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "RAWQUEUE-TEST",
            EnableOpenTest = false,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            VacTime = 1,
            RotateVol = 220,
            OpenHosize = 50,
            PHosize = 19,
            OpenPowerLo = 0, OpenPowerHi = 5000,
            OpenCurLo = 0, OpenCurHi = 50,
            QLo = 0, QHi = 1000,
            VacuumLo = 0, VacuumHi = 100,
            P2Lo = 0, P2Hi = 5000,
            EfficLo = 0, EfficHi = 100,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0; limit.PowerHi = 1e6;
            limit.CurLo = 0; limit.CurHi = 1e3;
            limit.QLo = 0; limit.QHi = 1e5;
            limit.VacLo = 0; limit.VacHi = 1e3;
            limit.P2Lo = 0; limit.P2Hi = 1e6;
            limit.EfficLo = 0; limit.EfficHi = 1e6;
        }
        return model;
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

    private sealed class FailingJournal(string directory) : ITestRunJournal
    {
        public Task BeginAsync(TestRunJournalEntry entry, CancellationToken ct = default) => Task.CompletedTask;

        public Task UpdateProgressAsync(string recId, int stepIndex, int totalSteps, string stepMessage, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task MarkResultPendingAsync(TestRecord record, string? rawRunDataJson = null, CancellationToken ct = default)
            => throw new IOException("synthetic journal write failure");

        public Task MarkResultPendingAsync(TestRecord record, TestRunData runData, CancellationToken ct = default)
            => throw new IOException("synthetic journal write failure");

        public Task MarkCompletedAsync(string recId, CancellationToken ct = default) => Task.CompletedTask;

        public Task MarkAbortedAsync(string recId, string reason, CancellationToken ct = default) => Task.CompletedTask;

        public IReadOnlyList<TestRunJournalEntry> GetUnfinished() => Array.Empty<TestRunJournalEntry>();

        public string GetEntryPath(string recId) => Path.Combine(directory, recId + ".journal.json");
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
