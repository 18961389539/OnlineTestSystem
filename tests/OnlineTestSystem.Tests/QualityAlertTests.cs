using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 主动质量预警引擎（SPC X-MR 判异）的落库与处置闭环测试。
/// 与 QualityStatisticsTests 用同一份规格快照夹具，保证控制图口径与过程能力表一致。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class QualityAlertTests : IDisposable
{
    private const string ModelName = "QA-ALERT";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualityAlertService _service;

    public QualityAlertTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_alert_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "alert.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _service = new QualityAlertService(_factory);
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────

    private static string SnapshotJson(double qLo = 40, double qHi = 60)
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

    private static TestRecord Record(string recId, DateTime time, bool ok, double q = 50)
        => new()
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
            SpecSnapshotJson = SnapshotJson()
        };

    private static QualityQuery Query(DateTime from, DateTime to, string? model = null)
        => new(from, to, model, null, QualityGroupBy.Day);

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static TestRecord[] Series(DateTime baseTime, IReadOnlyList<double> values, bool ok = true)
        => values.Select((v, i) => Record($"R{i}", baseTime.AddMinutes(i), ok, v)).ToArray();

    // ── 判异 ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task StableProcess_ProducesNoAlerts()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var values = Enumerable.Range(0, 14).Select(i => i % 2 == 0 ? 50.0 : 50.1).ToList();
        await SeedAsync(Series(baseTime, values));

        var result = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        Assert.Equal(0, result.Created);
        Assert.Empty(result.Alerts);
    }

    [Fact]
    public async Task PointBeyondControlLimit_RaisesCriticalAlert()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var values = Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? 50.0 : 50.2).ToList();
        values.Add(55.0); // 明显脱出控制限
        await SeedAsync(Series(baseTime, values));

        var result = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        var alert = Assert.Single(result.Alerts, a => a.Kind == QualityAlertKind.BeyondLimits);
        Assert.Equal(QualityAlertSeverity.Critical, alert.Severity);
        Assert.Equal(QualityStatisticsKeys.ItemFlow, alert.ItemKey);
        // 控制线必须随样本落库，便于复核判定依据
        Assert.NotNull(alert.CenterLine);
        Assert.NotNull(alert.Ucl);
        Assert.NotNull(alert.Lcl);
        Assert.True(alert.Ucl > alert.CenterLine);
    }

    /// <summary>
    /// 一条记录只解析一次规格快照、只摊平一次实测项，随后各测量项都从同一份摊平结果建序列。
    /// 这里用两个同时越界的测量项，确保重构后每个测量项仍能取到自己的值并独立判异。
    /// </summary>
    [Fact]
    public async Task MultipleMeasurementItems_EachBuiltFromSameFlattenedRecord()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var records = Enumerable.Range(0, 12)
            .Select(i =>
            {
                var record = Record($"R{i}", baseTime.AddMinutes(i), ok: true, i % 2 == 0 ? 50.0 : 50.2);
                record.TestOpenPower = i % 2 == 0 ? 400.0 : 400.2;
                return record;
            })
            .ToList();
        var last = Record("R12", baseTime.AddMinutes(12), ok: true, 55.0);
        last.TestOpenPower = 470.0;
        records.Add(last);
        await SeedAsync(records.ToArray());

        var result = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        Assert.Contains(result.Alerts, a =>
            a.Kind == QualityAlertKind.BeyondLimits && a.ItemKey == QualityStatisticsKeys.ItemFlow);
        Assert.Contains(result.Alerts, a =>
            a.Kind == QualityAlertKind.BeyondLimits && a.ItemKey == QualityStatisticsKeys.ItemPower);
    }

    [Fact]
    public async Task SustainedShiftOnOneSide_RaisesWarningAlert()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        // 前 6 点在均值下方，后 8 点整体抬高：连续 8 点位于中心线同侧
        var values = Enumerable.Repeat(49.0, 6).Concat(Enumerable.Repeat(51.0, 8)).ToList();
        await SeedAsync(Series(baseTime, values));

        var result = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        var alert = Assert.Single(result.Alerts, a => a.Kind == QualityAlertKind.ContinuousShift);
        Assert.Equal(QualityAlertSeverity.Warning, alert.Severity);
        Assert.True(alert.ViolationCount >= 7);
    }

    [Fact]
    public async Task VolatilitySpike_RaisesWarningAlert()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var values = Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? 50.0 : 50.1).ToList();
        values.Add(52.0); // 单步跳变，移动极差越过上控制限
        await SeedAsync(Series(baseTime, values));

        var result = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        var alert = Assert.Single(result.Alerts, a => a.Kind == QualityAlertKind.VolatilitySpike);
        Assert.Equal(QualityAlertSeverity.Warning, alert.Severity);
    }

    [Fact]
    public async Task ConsecutiveNgUnits_RaisesCriticalNgRunAlert()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(
            Record("R1", baseTime, ok: true),
            Record("R2", baseTime.AddMinutes(1), ok: false),
            Record("R3", baseTime.AddMinutes(2), ok: false),
            Record("R4", baseTime.AddMinutes(3), ok: false));

        var result = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        // 样本不足 12，SPC 不判异；只剩连续 NG 一条
        var alert = Assert.Single(result.Alerts);
        Assert.Equal(QualityAlertKind.NgSpike, alert.Kind);
        Assert.Equal(QualityAlertSeverity.Critical, alert.Severity);
        Assert.Equal(3, alert.ViolationCount);
    }

    // ── 幂等与闭环 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task RepeatedScan_IsIdempotent()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(
            Record("R1", baseTime, ok: true),
            Record("R2", baseTime.AddMinutes(1), ok: false),
            Record("R3", baseTime.AddMinutes(2), ok: false),
            Record("R4", baseTime.AddMinutes(3), ok: false));
        var query = Query(baseTime.Date, baseTime.Date);

        var first = await _service.EvaluateAsync(query);
        var second = await _service.EvaluateAsync(query);

        Assert.Equal(1, first.Created);
        Assert.Equal(0, second.Created);
        Assert.Single(second.Alerts);
    }

    [Fact]
    public async Task ConcurrentRepeatedScans_CreateOneAlertOnly()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(
            Record("R1", baseTime, ok: true),
            Record("R2", baseTime.AddMinutes(1), ok: false),
            Record("R3", baseTime.AddMinutes(2), ok: false),
            Record("R4", baseTime.AddMinutes(3), ok: false));
        var query = Query(baseTime.Date, baseTime.Date);

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => _service.EvaluateAsync(query)));

        Assert.Equal(1, results.Sum(x => x.Created));
        await using var db = _factory.CreateDbContext();
        Assert.Equal(1, await db.QualityAlerts.CountAsync());
    }

    [Fact]
    public async Task AcknowledgeThenResolve_TracksStatusAndOperator()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(
            Record("R1", baseTime, ok: true),
            Record("R2", baseTime.AddMinutes(1), ok: false),
            Record("R3", baseTime.AddMinutes(2), ok: false),
            Record("R4", baseTime.AddMinutes(3), ok: false));

        var scan = await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));
        int id = scan.Alerts.Single().Id;

        Assert.True(await _service.AcknowledgeAsync(id, "tester", "watching"));
        var acked = (await _service.QueryAsync(new QualityAlertQuery())).Single(x => x.Id == id);
        Assert.Equal(QualityAlertStatus.Acknowledged, acked.Status);
        Assert.Equal("tester", acked.AcknowledgedBy);
        Assert.Equal("watching", acked.Disposition);

        Assert.True(await _service.ResolveAsync(id, "tester", "replaced fixture"));
        var resolved = (await _service.QueryAsync(new QualityAlertQuery())).Single(x => x.Id == id);
        Assert.Equal(QualityAlertStatus.Resolved, resolved.Status);
        Assert.True(resolved.IsClosed);
        Assert.NotNull(resolved.ResolvedAt);
        Assert.Equal("replaced fixture", resolved.Disposition);
    }

    [Fact]
    public async Task ResolvedAlert_RearisingCreatesNewRecord()
    {
        var now = DateTime.Now;
        var query = Query(DateTime.Today.AddDays(-2), DateTime.Today.AddDays(2));

        await SeedAsync(
            Record("R1", now.AddMinutes(-10), ok: true),
            Record("R2", now.AddMinutes(-9), ok: false),
            Record("R3", now.AddMinutes(-8), ok: false),
            Record("R4", now.AddMinutes(-7), ok: false));

        var first = await _service.EvaluateAsync(query);
        int id = first.Alerts.Single(a => a.Kind == QualityAlertKind.NgSpike).Id;
        Assert.True(await _service.ResolveAsync(id, "tester", "fixed"));

        // 处置之后又出现连续 NG：应新开一条，而不是复用已闭环记录
        await SeedAsync(
            Record("R5", now.AddMinutes(10), ok: false),
            Record("R6", now.AddMinutes(11), ok: false),
            Record("R7", now.AddMinutes(12), ok: false));

        var second = await _service.EvaluateAsync(query);

        Assert.True(second.Created >= 1);
        Assert.Equal(2, second.Alerts.Count(a => a.Kind == QualityAlertKind.NgSpike));

        var third = await _service.EvaluateAsync(query);
        Assert.Equal(0, third.Created);
        Assert.Equal(2, third.Alerts.Count(a => a.Kind == QualityAlertKind.NgSpike));
    }

    // ── 控制图 ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task BuildChart_ReturnsPointsAndControlLines()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        var values = Enumerable.Range(0, 14).Select(i => 50.0 + (i % 3) * 0.2).ToList();
        await SeedAsync(Series(baseTime, values));

        var chart = await _service.BuildChartAsync(ModelName, QualityStatisticsKeys.ItemFlow, baseTime.Date, baseTime.Date);

        Assert.NotNull(chart);
        Assert.True(chart!.HasPoints);
        Assert.Equal(14, chart.SampleCount);
        Assert.Equal(ModelName, chart.ModelName);
        Assert.True(chart.Ucl > chart.CenterLine);
        Assert.True(chart.CenterLine > chart.Lcl);
    }

    /// <summary>
    /// 扫描期间不能一直占着质量预警门闩：每完成一台测试都会扫一次，长区间要拉几万条记录、
    /// 逐机型逐测量项建控制线，持闩期间操作员点「确认/处置预警」会一直转圈。
    /// 门闩只应保护「读现有预警 + 落库」那一段。
    /// </summary>
    [Fact]
    public async Task Scan_DoesNotHoldTheAlertGateWhileLoadingRecords()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(Series(baseTime, Enumerable.Range(0, 8).Select(i => 50.0 + i * 0.05).ToList()));

        var gated = new GateFirstContextFactory(_factory);
        var service = new QualityAlertService(gated);

        var scan = service.EvaluateAsync(Query(baseTime.Date, baseTime.Date));

        // 扫描已进入「读记录」阶段（并且被卡在这里）
        await gated.WaitForFirstCreateAsync().WaitAsync(TimeSpan.FromSeconds(5));

        using (await DatabaseWriteGate.EnterQualityAlertsAsync().WaitAsync(TimeSpan.FromSeconds(2)))
        {
            Assert.False(scan.IsCompleted, "the scan should still be computing, not finished");
        }

        gated.Release();
        var result = await scan.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.NotNull(result);
        Assert.True(result.Created + result.Updated >= 0);
    }

    /// <summary>
    /// AlertKey 是按 "类型|机型|项" 拼出来的，去重时用 StartsWith 前缀匹配。
    /// 机型名里的 '_' 是 SQL LIKE 的单字符通配符（QA_ALERT 的前缀能匹配到 QAXALERT 的行），
    /// 一旦某天这条查询被换成裸 SQL 或手写 LIKE（EF 的 StartsWith 会转义通配符，裸写法不会），
    /// 就会把别的机型的预警当成同一台设备的旧记录刷新掉。这条用例把边界钉住。
    /// </summary>
    [Fact]
    public async Task Scan_DoesNotMergeAlertsAcrossModelsWithLikeWildcards()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);

        static TestRecord R(string model, string id, DateTime time, bool ok)
        {
            var record = Record(id, time, ok);
            record.ModelName = model;
            record.Sn = model + "-" + id;
            return record;
        }

        // B 机型（QAXALERT）：先出现 3 连 NG → 生成预警 → 处置闭环 → 再次复现（产生带 # 的复现行）
        await SeedAsync(
            R("QAXALERT", "B1", baseTime, ok: true),
            R("QAXALERT", "B2", baseTime.AddMinutes(1), ok: false),
            R("QAXALERT", "B3", baseTime.AddMinutes(2), ok: false),
            R("QAXALERT", "B4", baseTime.AddMinutes(3), ok: false));
        await _service.EvaluateAsync(Query(baseTime.Date, baseTime.Date, "QAXALERT"));

        var firstB = (await _service.QueryAsync(new QualityAlertQuery(ModelName: "QAXALERT"))).Single();
        await _service.ResolveAsync(firstB.Id, "tester", "closed");

        // 复现必须晚于处置时间（服务端用 DateTime.Now 记 ResolvedAt），否则不会新开记录。
        var recurrenceBase = DateTime.Now.AddSeconds(2);
        await SeedAsync(
            R("QAXALERT", "B5", recurrenceBase, ok: false),
            R("QAXALERT", "B6", recurrenceBase.AddSeconds(1), ok: false),
            R("QAXALERT", "B7", recurrenceBase.AddSeconds(2), ok: false));
        await _service.EvaluateAsync(Query(recurrenceBase.Date, recurrenceBase.Date, "QAXALERT"));

        var recurrenceB = (await _service.QueryAsync(new QualityAlertQuery(ModelName: "QAXALERT")))
            .Single(x => x.Status == QualityAlertStatus.Open);
        Assert.Contains("#", recurrenceB.AlertKey);

        // A 机型（QA_ALERT，名字里的 '_' 正是 LIKE 通配符）：同样 3 连 NG
        await SeedAsync(
            R("QA_ALERT", "A1", baseTime, ok: true),
            R("QA_ALERT", "A2", baseTime.AddMinutes(1), ok: false),
            R("QA_ALERT", "A3", baseTime.AddMinutes(2), ok: false),
            R("QA_ALERT", "A4", baseTime.AddMinutes(3), ok: false));
        var scanA = await _service.ScanAsync(Query(baseTime.Date, baseTime.Date, "QA_ALERT"));

        // A 必须自己新开一条，而不是把 B 的复现行改写成 A
        Assert.Equal(1, scanA.Created);
        Assert.Equal(0, scanA.Updated);

        await using var db = _factory.CreateDbContext();
        var alerts = await db.QualityAlerts.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(3, alerts.Count);

        var bAlerts = alerts.Where(x => x.ModelName == "QAXALERT").ToList();
        Assert.Equal(2, bAlerts.Count);
        Assert.Single(alerts, x => x.ModelName == "QA_ALERT");
        Assert.Equal(recurrenceB.AlertKey,
            bAlerts.Single(x => x.Status == QualityAlertStatus.Open).AlertKey);
    }

    /// <summary>自动扫描只要计数，不该把最多 2000 条预警读回内存。</summary>
    [Fact]
    public async Task ScanAsync_ReturnsCountsWithoutLoadingTheAlertList()
    {
        var baseTime = new DateTime(2026, 12, 4, 8, 0, 0);
        await SeedAsync(
            Record("R1", baseTime, ok: true),
            Record("R2", baseTime.AddMinutes(1), ok: false),
            Record("R3", baseTime.AddMinutes(2), ok: false),
            Record("R4", baseTime.AddMinutes(3), ok: false));
        var query = Query(baseTime.Date, baseTime.Date);

        var counts = await _service.ScanAsync(query);
        Assert.True(counts.HasNew);
        Assert.Equal(1, counts.Created);

        // 再扫一次是幂等的：只有 Evaluate 会回列表，Scan 只给计数
        var again = await _service.ScanAsync(query);
        Assert.Equal(0, again.Created);
        Assert.Equal(1, again.Updated);

        var full = await _service.EvaluateAsync(query);
        Assert.NotEmpty(full.Alerts);
        Assert.Equal(again.Created, full.Created);
        Assert.Equal(again.Updated, full.Updated);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    /// <summary>第一次 CreateDbContextAsync 会卡住，用来把「扫描前半段」钉在原地观察门闩。</summary>
    private sealed class GateFirstContextFactory(IDbContextFactory<AppDbContext> inner) : IDbContextFactory<AppDbContext>
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _first = 1;

        public AppDbContext CreateDbContext() => inner.CreateDbContext();

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Interlocked.Exchange(ref _first, 0) == 1
                ? WaitThenCreateAsync(cancellationToken)
                : inner.CreateDbContextAsync(cancellationToken);

        public Task WaitForFirstCreateAsync() => _entered.Task;

        public void Release() => _release.TrySetResult();

        private async Task<AppDbContext> WaitThenCreateAsync(CancellationToken ct)
        {
            _entered.TrySetResult();
            await _release.Task.WaitAsync(ct);
            return inner.CreateDbContext();
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
