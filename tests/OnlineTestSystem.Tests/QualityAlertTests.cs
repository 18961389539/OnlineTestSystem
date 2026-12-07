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
