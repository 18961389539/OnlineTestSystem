using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class QualityInsightTests : IDisposable
{
    private const string ModelName = "INSIGHT-MODEL";
    private const string Model2 = "INSIGHT-MODEL-2";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualityInsightService _service;

    public QualityInsightTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_insight_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "insight.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using (var db = _factory.CreateDbContext())
        {
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
            db.VacuumSettings.AddRange(
                new VacuumModelSetting
                {
                    ModelName = ModelName,
                    LineNum = 1,
                    QLo = 40,
                    QHi = 60,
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
                    FlowUnit = FlowUnit.LiterPerSecond
                },
                new VacuumModelSetting
                {
                    ModelName = Model2,
                    LineNum = 1,
                    QLo = 4,
                    QHi = 6,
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
                    FlowUnit = FlowUnit.CubicMeterPerMinute
                });
            db.SaveChanges();
        }

        _service = new QualityInsightService(_factory);
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────

    private static string SnapshotJson(
        string profile = "Amend3a",
        bool eta = false,
        string modelName = ModelName,
        FlowUnit flowUnit = FlowUnit.LiterPerSecond,
        double qLo = 40,
        double qHi = 60,
        string environmentSource = "Sensor",
        EnvironmentDataQuality environmentQuality = EnvironmentDataQuality.Measured)
    {
        var model = new VacuumModelSetting
        {
            ModelName = modelName,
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
            FlowUnit = flowUnit,
            EnableOpenTest = true,
            EnableEta1Test = eta,
            EnableVacTest = true
        };

        return SpecSnapshot.From(
            model,
            new CalibrationProfile { ProfileKey = profile },
            new EnvironmentReading(20, 60, 101.3, environmentSource, environmentQuality)).ToJson();
    }

    private static TestRecord Record(
        string recId,
        string sn,
        DateTime time,
        bool ok,
        double q = 50,
        double power = 400,
        double current = 2,
        double vacuum = 10,
        double exportP = 0,
        string exportEta = "0",
        string? snapshot = null,
        double temp = 0,
        double humidity = 0,
        double pressure = 0,
        string model = ModelName,
        string unit = "L/s",
        int lineNum = 1)
        => new()
        {
            RecId = recId,
            Sn = sn,
            ModelName = model,
            LineNum = lineNum,
            AddTime = time,
            Unit = unit,
            TestQ = q,
            TestOpenPower = power,
            TestOpenCurrent = current,
            TestVacuum = vacuum,
            ExportP = exportP,
            ExportEta = exportEta,
            TestValue = ok ? "OK" : "NG",
            EnvTempC = temp,
            EnvHumiRh = humidity,
            EnvPressureKpa = pressure,
            SpecSnapshotJson = snapshot ?? SnapshotJson()
        };

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query(DateTime from, DateTime to, string? model = null)
        => new(from, to, model, null, QualityGroupBy.Day);

    /// <summary>
    /// 回归：洞察页的查询构造曾经只有 ModelName、没有 LineNum，
    /// 按产线筛选时会把其它产线的记录一起算进去，而且不报错——只是数字对不上。
    /// </summary>
    [Fact]
    public async Task Build_FiltersByLineNumber()
    {
        await SeedAsync(
            Record("r1", "sn1", new DateTime(2026, 3, 1, 8, 0, 0), ok: true, lineNum: 1),
            Record("r2", "sn2", new DateTime(2026, 3, 1, 9, 0, 0), ok: false, lineNum: 2));

        var all = await _service.BuildAsync(Query(new DateTime(2026, 3, 1), new DateTime(2026, 3, 1)));
        var line1 = await _service.BuildAsync(
            new QualityQuery(new DateTime(2026, 3, 1), new DateTime(2026, 3, 1), LineNum: 1));

        Assert.Equal(2, all.RecordsAnalyzed);
        Assert.Equal(1, line1.RecordsAnalyzed);
    }

    // ── 一次通过率 / 复测 ─────────────────────────────────────────────────

    [Fact]
    public async Task FirstPass_GroupsBySnAndCalculatesRecovery()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        await SeedAsync(
            Record("R1", "SN-A", t, ok: false),
            Record("R2", "SN-A", t.AddMinutes(1), ok: true),
            Record("R3", "SN-B", t, ok: true),
            Record("R4", "SN-C", t, ok: false),
            Record("R5", "SN-C", t.AddMinutes(1), ok: false),
            Record("R6", "SN-C", t.AddMinutes(2), ok: true));

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));
        var firstPass = summary.FirstPass;

        Assert.True(firstPass.BarcodeTraceable);
        Assert.Equal(3, firstPass.Units);
        Assert.Equal(1, firstPass.FirstPassOk);
        Assert.Equal(3, firstPass.FinalOk);
        Assert.Equal(2, firstPass.RetestedUnits);
        Assert.Equal(3, firstPass.ExtraRecords);
        Assert.Equal(2, firstPass.Recovered);
        Assert.Equal(33.3, firstPass.FpyPercent);
        Assert.Equal(100.0, firstPass.FinalYieldPercent);
        Assert.Equal(100.0, firstPass.RecoveryPercent);

        Assert.Equal(2, summary.Retests.Count);
        Assert.Equal("SN-C", summary.Retests[0].Sn);
        Assert.Equal(3, summary.Retests[0].TestCount);
        Assert.Equal("NG", summary.Retests[0].FirstResult);
        Assert.Equal("OK", summary.Retests[0].FinalResult);
    }

    [Fact]
    public async Task FirstPass_IsUnavailableWhenSnEqualsRecId()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        await SeedAsync(
            Record("R1", "R1", t, ok: true),
            Record("R2", "R2", t.AddMinutes(1), ok: false));

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.False(summary.FirstPass.BarcodeTraceable);
        Assert.False(summary.FirstPass.HasData);
        Assert.Equal(0, summary.FirstPass.Units);
        Assert.Equal(2, summary.FirstPass.UntraceableRecords);
        Assert.Empty(summary.Retests);
    }

    [Fact]
    public async Task FirstPass_MixedTraceabilityExcludesUntraceableRecords()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        await SeedAsync(
            Record("R1", "SN-1", t, ok: true),
            Record("R2", "SN-1", t.AddMinutes(1), ok: true),
            Record("R3", "R3", t, ok: true),
            Record("R4", "R4", t, ok: false));

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.True(summary.FirstPass.BarcodeTraceable);
        Assert.Equal(1, summary.FirstPass.Units);
        Assert.Equal(1, summary.FirstPass.FinalOk);
        Assert.Equal(2, summary.FirstPass.UntraceableRecords);
    }

    // ── 环境相关性 ───────────────────────────────────────────────────────

    [Fact]
    public async Task Environment_CorrelatesAndExcludesDefaultValues()
    {
        var t = new DateTime(2026, 12, 4, 8, 0, 0);
        var records = new List<TestRecord>();

        for (int i = 0; i < 12; i++)
        {
            records.Add(Record(
                $"R{i}",
                $"SN-{i}",
                t.AddMinutes(i),
                ok: true,
                q: 40 + i,
                temp: 20.1 + i * 0.1,
                humidity: 50,
                pressure: 101.0));
        }

        // 默认环境值：不参与相关性计算
        string defaultEnvSnap = SnapshotJson(
            environmentSource: "Default",
            environmentQuality: EnvironmentDataQuality.Default);
        records.Add(Record("R12", "SN-12", t.AddMinutes(12), ok: true, q: 50, temp: 20.0, humidity: 60, pressure: 101.3, snapshot: defaultEnvSnap));
        records.Add(Record("R13", "SN-13", t.AddMinutes(13), ok: true, q: 50, temp: 20.0, humidity: 60, pressure: 101.3, snapshot: defaultEnvSnap));

        await SeedAsync(records.ToArray());

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));
        var flow = Assert.Single(summary.Environment, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);

        Assert.Equal(2, summary.EnvironmentExcludedRecords);
        Assert.Equal(ModelName, flow.ModelName);
        Assert.Equal(12, flow.SampleCount);
        Assert.True(flow.HasEnoughSamples);
        Assert.Equal(1.0, flow.TemperatureR);
        Assert.Null(flow.HumidityR);
        Assert.Null(flow.PressureR);
    }

    [Fact]
    public async Task Environment_GroupsByModelAndUnit()
    {
        var t = new DateTime(2026, 12, 4, 8, 0, 0);
        var records = new List<TestRecord>();

        for (int i = 0; i < 12; i++)
        {
            records.Add(Record(
                $"A{i}", $"SN-A-{i}", t.AddMinutes(i), ok: true,
                q: 40 + i, temp: 20.1 + i * 0.1, humidity: 50, pressure: 101.0));

            records.Add(Record(
                $"B{i}", $"SN-B-{i}", t.AddMinutes(i + 20), ok: true,
                q: 4 + i * 0.1, temp: 21.0 + i * 0.1, humidity: 55, pressure: 100.8,
                snapshot: SnapshotJson(modelName: Model2, flowUnit: FlowUnit.CubicMeterPerMinute, qLo: 4, qHi: 6),
                model: Model2, unit: "m³/min"));
        }

        await SeedAsync(records.ToArray());

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));
        var flows = summary.Environment.Where(x => x.ItemKey == QualityStatisticsKeys.ItemFlow).ToList();

        Assert.Equal(2, flows.Count);
        Assert.Contains(flows, x => x.ModelName == ModelName && x.Unit == "L/s");
        Assert.Contains(flows, x => x.ModelName == Model2 && x.Unit == "m³/min");
        Assert.All(flows, x => Assert.True(x.HasEnoughSamples));
    }

    // ── 标定档对比 ───────────────────────────────────────────────────────

    [Fact]
    public async Task Calibration_GroupsByProfileAndMarksUnknownSnapshot()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        await SeedAsync(
            Record("R1", "SN-1", t, ok: true, q: 50, exportP: 500, exportEta: "70", snapshot: SnapshotJson("Amend3a", eta: true)),
            Record("R2", "SN-2", t.AddMinutes(1), ok: true, q: 52, exportP: 520, exportEta: "72", snapshot: SnapshotJson("Amend3a", eta: true)),
            Record("R3", "SN-3", t.AddMinutes(2), ok: true, q: 55, exportP: 540, exportEta: "74", snapshot: SnapshotJson("Amend3b", eta: true)),
            Record("R4", "SN-4", t.AddMinutes(3), ok: false, q: 60, exportP: 560, exportEta: "76", snapshot: ""));

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.Equal(3, summary.Calibrations.Count);

        var amend3a = Assert.Single(summary.Calibrations, x => x.ProfileKey == "Amend3a");
        Assert.True(amend3a.FromSnapshot);
        Assert.Equal(2, amend3a.Count);
        Assert.Equal(51.0, amend3a.MeanQ);
        Assert.Equal(510.0, amend3a.MeanP2);
        Assert.Equal(71.0, amend3a.MeanEta);
        Assert.Equal("L/s", amend3a.QUnit);
        Assert.Equal("W", amend3a.P2Unit);
        Assert.Equal("%", amend3a.EtaUnit);
        Assert.Equal("kPa", amend3a.VacuumUnit);

        var unknown = Assert.Single(summary.Calibrations, x => x.ProfileKey == QualityInsightKeys.UnknownProfile);
        Assert.False(unknown.FromSnapshot);
        Assert.Equal(1, unknown.Count);
    }

    // ── 性能余量 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Margin_ComputesMeanP5AndCriticalCount()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        double[] values = { 50, 41, 59, 60, 40, 45 };
        var records = values
            .Select((q, i) => Record($"R{i}", $"SN-{i}", t.AddMinutes(i), ok: true, q: q))
            .ToArray();

        await SeedAsync(records);

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));
        var flow = Assert.Single(summary.Margins, x => x.ItemKey == QualityStatisticsKeys.ItemFlow);

        Assert.Equal(6, flow.Count);
        Assert.Equal(14.2, flow.MeanMarginPercent);
        Assert.Equal(0.0, flow.P5MarginPercent);
        Assert.Equal(4, flow.CriticalCount);
        Assert.Equal(66.7, flow.CriticalRatePercent);
        Assert.Equal(0, flow.MissingSnapshotCount);
        Assert.False(flow.HasCurrentLimitFallback);
    }

    [Fact]
    public async Task Margin_SkipsRecordsWithoutSnapshot()
    {
        var t = new DateTime(2026, 12, 4, 9, 0, 0);
        await SeedAsync(Record("R1", "SN-1", t, ok: true, q: 50, snapshot: ""));

        var summary = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.Equal(1, summary.MissingSnapshotRecords);
        Assert.Empty(summary.Margins);
    }

    [Fact]
    public async Task EmptyRange_ReturnsEmptySummary()
    {
        var date = new DateTime(2026, 12, 4);
        var summary = await _service.BuildAsync(Query(date, date));

        Assert.False(summary.HasData);
        Assert.Equal(0, summary.RecordsAnalyzed);
        Assert.False(summary.FirstPass.BarcodeTraceable);
        Assert.Empty(summary.Retests);
        Assert.Empty(summary.Environment);
        Assert.Empty(summary.Calibrations);
        Assert.Empty(summary.Margins);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不应影响测试结果
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
