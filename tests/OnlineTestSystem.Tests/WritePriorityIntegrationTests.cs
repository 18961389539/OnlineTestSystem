using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 主记录与后台原始数据写入竞争验收：
/// 主记录等待 ≤30ms、正常保存 ≤80ms、后台归档额外等待 ≤50ms；
/// 重复主记录 0、重复产量累计 0、采样明细缺失 0。
/// </summary>
[Collection(DatabaseGateSerialCollection.Name)]
public class WritePriorityIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_write_priority_{Guid.NewGuid():N}");
    private readonly TestDbFactory _factory;
    private readonly OnlineTestRepository _repo;

    public WritePriorityIntegrationTests()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "priority.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        db.Database.EnsureCreated();
        _repo = new OnlineTestRepository(_factory);
    }

    [Fact]
    public async Task MainRecordPriority_MeetsAcceptanceTargetsUnderBackgroundRawDataLoad()
    {
        const int baselineCount = 25;
        const int backgroundCount = 30;
        const int rawRunCount = 10;
        const int samplesPerRun = 150;

        // ── 1) 无后台负载：正常主记录保存基线 ───────────────────────────────
        DatabaseWriteMetrics.Reset();
        var baselineSaveMs = new List<double>(baselineCount);
        int expectedOk = 0;
        for (int i = 0; i < baselineCount; i++)
        {
            TestRecord record = NewRecord($"BASE-{i}", i % 2 == 0 ? "OK" : "NG");
            if (record.TestValue == "OK") expectedOk++;

            var sw = Stopwatch.StartNew();
            ShiftStatistics stats = await _repo.RecordTestResultAndUpdateStatsAsync(record, "SHIFT-PRIORITY");
            sw.Stop();
            baselineSaveMs.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal(i + 1, stats.TotalNum);
        }
        DatabaseWriteMetricSnapshot? baselineMetrics = DatabaseWriteMetrics.GetSnapshot("main-record");
        Assert.NotNull(baselineMetrics);

        // ── 2) 后台持续保存原始采样明细（中优先级），主记录（最高优先级）穿插落库 ──
        var rawRuns = Enumerable.Range(0, rawRunCount)
            .Select(i => BuildRawRun($"RAW-PRIO-{i}", samplesPerRun))
            .ToList();
        DatabaseWriteMetrics.Reset();

        Task background = Task.Run(async () =>
        {
            foreach (TestRunData run in rawRuns)
                await _repo.SaveTestRunAsync(run);
        });

        var backgroundSaveMs = new List<double>(backgroundCount);
        for (int i = 0; i < backgroundCount; i++)
        {
            // 模拟产线节拍（真实测试间隔远大于此），同时给后台事务启动窗口。
            await Task.Delay(2);
            TestRecord record = NewRecord($"BG-{i}", i % 2 == 0 ? "OK" : "NG");
            if (record.TestValue == "OK") expectedOk++;

            var sw = Stopwatch.StartNew();
            ShiftStatistics stats = await _repo.RecordTestResultAndUpdateStatsAsync(record, "SHIFT-PRIORITY");
            sw.Stop();
            backgroundSaveMs.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal(baselineCount + i + 1, stats.TotalNum);
        }
        await background.WaitAsync(TimeSpan.FromSeconds(60));

        DatabaseWriteMetricSnapshot? loadedMetrics = DatabaseWriteMetrics.GetSnapshot("main-record");
        Assert.NotNull(loadedMetrics);
        Assert.True(loadedMetrics!.SampleCount >= backgroundCount);

        double baselineSaveP95 = P95(baselineSaveMs);
        double backgroundSaveP95 = P95(backgroundSaveMs);
        double mainWaitP95 = loadedMetrics.WaitP95Ms;
        double extraWaitP95 = Math.Max(0, mainWaitP95 - baselineMetrics!.WaitP95Ms);

        Assert.True(baselineSaveP95 <= 80,
            $"正常主记录保存 P95={baselineSaveP95:F2}ms，超过 80ms");
        Assert.True(backgroundSaveP95 <= 80,
            $"后台写入期间主记录保存 P95={backgroundSaveP95:F2}ms，超过 80ms");
        Assert.True(mainWaitP95 <= 30,
            $"主记录等待写入锁 P95={mainWaitP95:F2}ms，超过 30ms");
        Assert.True(extraWaitP95 <= 50,
            $"后台归档对主记录造成的额外等待 P95={extraWaitP95:F2}ms，超过 50ms");

        // ── 3) 持久化完整性：重复主记录 0 / 重复累计产量 0 / 采样明细缺失 0 ──
        await using var db = await _factory.CreateDbContextAsync();
        int expectedRecords = baselineCount + backgroundCount;
        Assert.Equal(expectedRecords, await db.TestRecords.CountAsync());
        Assert.Equal(expectedRecords, await db.TestRecords.Select(x => x.RecId).Distinct().CountAsync());

        var storedStats = await db.ShiftStatistics.AsNoTracking().SingleAsync();
        Assert.Equal(expectedRecords, storedStats.TotalNum);
        Assert.Equal(expectedOk, storedStats.OkNum);
        Assert.Equal(expectedRecords - expectedOk, storedStats.NgNum);

        Assert.Equal(rawRunCount, await db.TestRuns.CountAsync());
        var runs = await db.TestRuns.AsNoTracking().ToListAsync();
        Assert.All(runs, run => Assert.Equal(samplesPerRun, run.SampleCount));
        Assert.Equal(rawRunCount * samplesPerRun, await db.TestSamples.CountAsync());
        Assert.Equal(rawRunCount * samplesPerRun,
            await db.TestSamples.CountAsync(x => x.RunRecId.StartsWith("RAW-PRIO-")));
    }

    private static TestRecord NewRecord(string recId, string result) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = "PRIORITY-MODEL",
        TestQ = 50,
        TestValue = result,
        AddTime = DateTime.Now
    };

    private static TestRunData BuildRawRun(string recId, int sampleCount)
    {
        var started = new DateTime(2026, 12, 30, 9, 0, 0);
        var samples = Enumerable.Range(1, sampleCount).Select(i => new TestSample
        {
            RunRecId = recId,
            Step = "OPEN",
            Sequence = i,
            Stage = i % 3 == 0 ? "Stability" : "Formal",
            ElapsedMs = i * 25L,
            VoltageV = 220.0,
            CurrentA = 3.4,
            PowerW = 600 + (i % 50),
            FrequencyHz = 50.0,
            VacuumKpa = 10.2,
            FlowLps = 25.5,
            InletPowerW = 650,
            InletEfficiencyPct = 60,
            AmbientTempC = 20,
            AmbientHumidityRh = 60,
            AmbientPressureKpa = 101.3,
            Quality = i % 17 == 0 ? "Abnormal" : "Ok",
            QualityReason = i % 17 == 0 ? "StabilityTimeout" : string.Empty,
            ProcessedPowerW = 600 + (i % 50),
            SampledAt = started.AddMilliseconds(i * 25)
        }).ToList();

        return new TestRunData
        {
            Run = new TestRun
            {
                RecId = recId,
                Sn = "SN-" + recId,
                ModelName = "PRIORITY-MODEL",
                LineNum = 1,
                TestValue = "OK",
                Standard = "CN",
                StartedAt = started,
                EndedAt = started.AddSeconds(5),
                DurationMs = 5000,
                StepCount = 1,
                SampleCount = sampleCount,
                AbnormalSampleCount = samples.Count(x => x.Quality != "Ok")
            },
            Steps = new List<TestStepRecord>
            {
                new()
                {
                    Step = "OPEN",
                    StepOrder = 1,
                    StartedAt = started,
                    EndedAt = started.AddSeconds(5),
                    DurationMs = 5000,
                    SampleCount = sampleCount,
                    AbnormalSampleCount = samples.Count(x => x.Quality != "Ok")
                }
            },
            Samples = samples
        };
    }

    private static double P95(List<double> values)
    {
        var sorted = values.OrderBy(x => x).ToList();
        int index = (int)Math.Ceiling(sorted.Count * 0.95) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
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

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
