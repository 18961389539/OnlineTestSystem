using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// SPC 质量预警增量计算验收：轻量投影、增量更新与全量结果一致、
/// 自动重建触发条件、缓存损坏恢复，以及 2 万条历史下的增量性能。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class SpcIncrementalTests : IDisposable
{
    private const string ModelName = "SPC-INC";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualityAlertService _service;
    private readonly string _snapshotJson = BuildSnapshot(qHi: 60);

    public SpcIncrementalTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_spc_inc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "spc.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _service = new QualityAlertService(_factory);
    }

    [Fact]
    public async Task IncrementalScan_MatchesFullScan_AndReadsOnlyNewRowsAfterWarm()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var records = Enumerable.Range(0, 14)
            .Select(i => Record($"R{i:D3}", baseTime.AddMinutes(i), ok: true, q: i % 2 == 0 ? 50.0 : 50.2))
            .ToArray();
        await SeedAsync(records);

        var store = new SpcStateStore(Path.Combine(_tempDir, "state"));
        var analyzer = new SpcIncrementalAnalyzer(_factory, store);
        var query = Query(baseTime.Date, baseTime.Date);

        var first = await analyzer.AnalyzeAsync(query);
        Assert.True(first.Rebuilt);
        Assert.Equal(14, first.WindowRecordCount);

        // 正常新增一台：只加载水位之后的这一行，不重读七天明细。
        await SeedAsync(Record("R014", baseTime.AddMinutes(14), ok: true, q: 55.0));
        var second = await analyzer.AnalyzeAsync(query);
        Assert.False(second.Rebuilt);
        Assert.Equal(1, second.RowsLoaded);
        Assert.Equal(15, second.WindowRecordCount);

        // 触发预警并对比全量从零计算（内存状态全空，强制重建）候选完全一致。
        Assert.NotEmpty(second.Candidates);
        await AssertMatchesFullAsync(query, settings: null, second.Candidates);

        // 再重复扫描（模拟待补存重放/重复触发）不得改变已落库结果。
        await _service.ScanAsync(query);
        var firstAlerts = await CaptureAlertsAsync(query);
        await _service.ScanAsync(query);
        var afterReplay = await CaptureAlertsAsync(query);
        Assert.NotEmpty(firstAlerts);
        Assert.Equal(firstAlerts, afterReplay);
    }

    [Fact]
    public async Task RepeatedScans_DoNotDuplicateWindowSamples()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(
            Record("R1", baseTime, ok: true, q: 50),
            Record("R2", baseTime.AddMinutes(1), ok: false, q: 50),
            Record("R3", baseTime.AddMinutes(2), ok: false, q: 50),
            Record("R4", baseTime.AddMinutes(3), ok: false, q: 50));
        var query = Query(baseTime.Date, baseTime.Date);

        var first = await _service.EvaluateAsync(query);
        var second = await _service.EvaluateAsync(query);
        var third = await _service.EvaluateAsync(query);

        Assert.Equal(1, first.Created);
        Assert.Equal(0, second.Created);
        Assert.Equal(0, third.Created);
        // 样本数应保持 4，重复扫描不能把同一批记录再并进窗口。
        Assert.All(third.Alerts, a => Assert.Equal(4, a.SampleCount));
    }

    [Fact]
    public async Task OutOfOrderBackfill_TriggersRebuildAndMatchesFull()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var store = new SpcStateStore(Path.Combine(_tempDir, "state"));
        var analyzer = new SpcIncrementalAnalyzer(_factory, store);
        var query = Query(baseTime.Date, baseTime.Date);

        var seeded = Enumerable.Range(0, 14)
            .Where(i => i != 5) // 先留一个时间空位
            .Select(i => Record($"R{i:D3}", baseTime.AddMinutes(i), ok: true, q: i % 2 == 0 ? 50.0 : 50.2))
            .ToArray();
        await SeedAsync(seeded);
        await analyzer.AnalyzeAsync(query);

        // 补存一条更早的历史记录（乱序写入）→ 必须重建窗口。
        await SeedAsync(Record("R005", baseTime.AddMinutes(5), ok: true, q: 52.0));
        var afterBackfill = await analyzer.AnalyzeAsync(query);
        Assert.True(afterBackfill.Rebuilt);
        Assert.Equal(14, afterBackfill.WindowRecordCount);

        await AssertMatchesFullAsync(query, settings: null, afterBackfill.Candidates);
    }

    [Fact]
    public async Task DeletedOrArchivedRecord_TriggersRebuildAndMatchesFull()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var store = new SpcStateStore(Path.Combine(_tempDir, "state"));
        var analyzer = new SpcIncrementalAnalyzer(_factory, store);
        var query = Query(baseTime.Date, baseTime.Date);

        await SeedAsync(Enumerable.Range(0, 14)
            .Select(i => Record($"R{i:D3}", baseTime.AddMinutes(i), ok: true, q: i % 2 == 0 ? 50.0 : 50.2))
            .ToArray());
        await analyzer.AnalyzeAsync(query);

        await using (var db = await _factory.CreateDbContextAsync())
        {
            var victim = await db.TestRecords.SingleAsync(x => x.RecId == "R007");
            db.TestRecords.Remove(victim);
            await db.SaveChangesAsync();
        }

        var afterDelete = await analyzer.AnalyzeAsync(query);
        Assert.True(afterDelete.Rebuilt);
        Assert.Equal(13, afterDelete.WindowRecordCount);

        await AssertMatchesFullAsync(query, settings: null, afterDelete.Candidates);
    }

    [Fact]
    public async Task RecipeVersionChange_TriggersRebuildAndMatchesFull()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var store = new SpcStateStore(Path.Combine(_tempDir, "state"));
        var analyzer = new SpcIncrementalAnalyzer(_factory, store);
        var query = Query(baseTime.Date, baseTime.Date);

        await SeedAsync(Enumerable.Range(0, 14)
            .Select(i => Record($"R{i:D3}", baseTime.AddMinutes(i), ok: true, q: i % 2 == 0 ? 50.0 : 50.2))
            .ToArray());
        await analyzer.AnalyzeAsync(query);

        var newVersionJson = BuildSnapshot(qHi: 65);
        var changed = Record("R014", baseTime.AddMinutes(14), ok: true, q: 55.0);
        changed.SpecSnapshotJson = newVersionJson;
        await SeedAsync(changed);

        var afterVersion = await analyzer.AnalyzeAsync(query);
        Assert.True(afterVersion.Rebuilt);
        Assert.Equal(15, afterVersion.WindowRecordCount);

        await AssertMatchesFullAsync(query, settings: null, afterVersion.Candidates);
    }

    [Fact]
    public async Task RuleChange_RecomputesCandidatesWithNewSettings()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var values = Enumerable.Repeat(49.0, 6).Concat(Enumerable.Repeat(51.0, 8)).ToList();
        await SeedAsync(values.Select((v, i) =>
            Record($"R{i:D3}", baseTime.AddMinutes(i), ok: true, q: v)).ToArray());
        var query = Query(baseTime.Date, baseTime.Date);

        var store = new SpcStateStore(Path.Combine(_tempDir, "state"));
        var analyzer = new SpcIncrementalAnalyzer(_factory, store);
        var strictSettings = new AlertRuleSettings(MinSamples: 4, SigmaLimit: 3.0, RunLength: 4, NgRunLength: 3);
        var outcome = await analyzer.AnalyzeAsync(query, strictSettings);
        await AssertMatchesFullAsync(query, strictSettings, outcome.Candidates);
        Assert.Contains(outcome.Candidates, c => c.Kind == QualityAlertKind.ContinuousShift);

        await _service.ScanAsync(query, strictSettings);
        Assert.Contains(await CaptureAlertsAsync(query), a => a.Kind == QualityAlertKind.ContinuousShift);
    }

    [Fact]
    public async Task WindowCrossingDay_TriggersRebuildAndMatchesFull()
    {
        var day1 = new DateTime(2026, 12, 4, 8, 0, 0);
        var day2 = day1.AddDays(1);
        await SeedAsync(Enumerable.Range(0, 14)
            .Select(i => Record($"R{i:D3}", day1.AddMinutes(i), ok: true, q: i % 2 == 0 ? 50.0 : 50.2))
            .Concat(Enumerable.Range(0, 6)
                .Select(i => Record($"D2-{i:D3}", day2.AddMinutes(i), ok: true, q: 50.1)))
            .ToArray());

        var store = new SpcStateStore(Path.Combine(_tempDir, "state"));
        var analyzer = new SpcIncrementalAnalyzer(_factory, store);
        await analyzer.AnalyzeAsync(Query(day1.Date, day1.Date));

        var expanded = Query(day1.Date, day2.Date);
        var afterRollover = await analyzer.AnalyzeAsync(expanded);
        Assert.True(afterRollover.Rebuilt);
        Assert.Equal(20, afterRollover.WindowRecordCount);

        await AssertMatchesFullAsync(expanded, settings: null, afterRollover.Candidates);
    }

    [Fact]
    public async Task CorruptStateCache_RebuildsFromDatabaseWithoutLosingResults()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(Enumerable.Range(0, 14)
            .Select(i => Record($"R{i:D3}", baseTime.AddMinutes(i), ok: true, q: i % 2 == 0 ? 50.0 : 50.2))
            .ToArray());
        string stateDir = Path.Combine(_tempDir, "corrupt-state");
        var service = new QualityAlertService(_factory, new SpcStateStore(stateDir));
        var query = Query(baseTime.Date, baseTime.Date);

        await service.ScanAsync(query);
        Assert.NotEmpty(Directory.GetFiles(stateDir));

        foreach (string file in Directory.GetFiles(stateDir))
            await File.WriteAllTextAsync(file, "{corrupted-cache");

        var afterCorrupt = await service.ScanAsync(query);
        Assert.True(afterCorrupt.Updated >= 0);

        var incrementalAlerts = await CaptureAlertsAsync(query);
        var fullService = new QualityAlertService(_factory, new SpcStateStore());
        await fullService.EvaluateAsync(query);
        Assert.Equal(await CaptureAlertsAsync(query), incrementalAlerts);
        Assert.NotEmpty(Directory.GetFiles(stateDir, "*.state.json"));
    }

    [Fact]
    public async Task IncrementalAnalysis_With20kHistory_CompletesWithin100ms()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await using (var db = await _factory.CreateDbContextAsync())
        {
            var records = new List<TestRecord>(20_000);
            for (int i = 0; i < 20_000; i++)
            {
                var record = Record(
                    $"H{i:D5}",
                    baseTime.AddMilliseconds(i * 500),
                    ok: true,
                    q: i % 2 == 0 ? 50.0 : 50.1);
                records.Add(record);
            }
            db.TestRecords.AddRange(records);
            await db.SaveChangesAsync();
        }

        var query = Query(baseTime.Date, baseTime.Date);
        // 冷启动：首次建立窗口状态（允许较慢）。
        await _service.ScanAsync(query);

        // 正常新增一台后，窗口只并入这一条并在内存完整序列上重算。
        await SeedAsync(Record("H20000", baseTime.AddHours(4), ok: true, q: 50.05));

        var sw = Stopwatch.StartNew();
        await _service.ScanAsync(query);
        sw.Stop();

        Console.WriteLine($"BENCH spc incremental 20k: {sw.Elapsed.TotalMilliseconds:F1}ms");
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(100),
            $"Incremental SPC analysis took {sw.Elapsed.TotalMilliseconds:F1}ms (>100ms)");
    }

    private async Task AssertMatchesFullAsync(
        QualityQuery query,
        AlertRuleSettings? settings,
        IReadOnlyList<SpcAlertCandidate> incremental)
    {
        var fullAnalyzer = new SpcIncrementalAnalyzer(_factory, new SpcStateStore());
        var expected = await fullAnalyzer.AnalyzeAsync(query, settings);
        Assert.Equal(expected.Candidates.ToList(), incremental.ToList());
    }

    private async Task<List<AlertSnapshot>> CaptureAlertsAsync(QualityQuery query)
    {
        await using var db = await _factory.CreateDbContextAsync();
        var alerts = await db.QualityAlerts.AsNoTracking()
            .Where(a => a.ModelName == ModelName)
            .OrderBy(a => a.AlertKey)
            .ThenBy(a => a.WindowEnd)
            .ToListAsync();
        return alerts.Select(a => new AlertSnapshot(
            a.AlertKey, a.Kind, a.Severity, a.ModelName, a.ItemKey, a.Unit, a.RuleKey,
            a.Value, a.CenterLine, a.Ucl, a.Lcl, a.SampleCount, a.ViolationCount,
            a.WindowStart, a.WindowEnd, a.Message)).ToList();
    }

    private static string BuildSnapshot(double qLo = 40, double qHi = 60)
    {
        var model = new VacuumModelSetting
        {
            ModelName = ModelName,
            QLo = qLo,
            QHi = qHi,
            OpenPowerLo = 0,
            OpenPowerHi = 800,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true
        };
        return SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
    }

    private TestRecord Record(string recId, DateTime time, bool ok, double q) => new()
    {
        RecId = recId,
        Sn = "SN-" + recId,
        ModelName = ModelName,
        LineNum = 1,
        AddTime = time,
        Unit = "L/s",
        TestQ = q,
        TestOpenPower = 400,
        TestOpenCurrent = 2,
        TestVacuum = 10,
        ExportP = 0,
        ExportEta = "0",
        TestValue = ok ? "OK" : "NG",
        SpecSnapshotJson = _snapshotJson
    };

    private static QualityQuery Query(DateTime from, DateTime to, string? model = null)
        => new(from, to, model, null, QualityGroupBy.Day);

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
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

    private sealed record AlertSnapshot(
        string AlertKey,
        QualityAlertKind Kind,
        QualityAlertSeverity Severity,
        string ModelName,
        string ItemKey,
        string Unit,
        string RuleKey,
        double? Value,
        double? CenterLine,
        double? Ucl,
        double? Lcl,
        int SampleCount,
        int ViolationCount,
        DateTime WindowStart,
        DateTime WindowEnd,
        string Message);

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
