using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 空气性能曲线统计：孔位描述统计与分项能力、曲线级特征、异常曲线识别与分组口径。
/// </summary>
public class QualityCurveTests : IDisposable
{
    private const string ModelName = "CURVE-QA";
    private static readonly CalibrationProfile Profile = new() { ProfileKey = "BoxB" };

    private readonly string _tempDir;
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly QualityCurveService _service;

    public QualityCurveTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_curve_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "curve.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _service = new QualityCurveService(_factory);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────

    private static VacuumModelSetting Model(Action<VacuumModelSetting>? mutate = null)
    {
        var model = new VacuumModelSetting
        {
            ModelName = ModelName,
            QLo = 40,
            QHi = 80,
            OpenPowerLo = 0,
            OpenPowerHi = 900,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableEta2Test = true,
            EnableEta3Test = true,
            EnableVacTest = true,
            OpenHosize = 50,
            PHosize = 19,
            PHosize2 = 23,
            PHosize3 = 16,
            CalibrationProfileKey = "BoxB"
        };
        model.EnsureStepLimits();

        var open = model.StepLimits.First(x => x.Step == TestSteps.Open);
        open.QLo = 40;
        open.QHi = 80;
        open.VacLo = 0;
        open.VacHi = 10;

        var eta1 = model.StepLimits.First(x => x.Step == TestSteps.Eta1);
        eta1.P2Lo = 100; eta1.P2Hi = 300; eta1.EfficLo = 10; eta1.EfficHi = 60;
        var eta2 = model.StepLimits.First(x => x.Step == TestSteps.Eta2);
        eta2.P2Lo = 150; eta2.P2Hi = 400; eta2.EfficLo = 15; eta2.EfficHi = 65;
        var eta3 = model.StepLimits.First(x => x.Step == TestSteps.Eta3);
        eta3.P2Lo = 80; eta3.P2Hi = 350; eta3.EfficLo = 10; eta3.EfficHi = 60;

        var vac = model.StepLimits.First(x => x.Step == TestSteps.Vac);
        vac.PowerLo = 0; vac.PowerHi = 900; vac.VacLo = 15; vac.VacHi = 40;

        mutate?.Invoke(model);
        return model;
    }

    private static string SnapshotJson(Action<VacuumModelSetting>? mutate = null)
        => SpecSnapshot.From(Model(mutate), Profile).ToJson();

    private static double P2At(double q) => -0.15 * q * q + 11.0 * q;

    /// <summary>标准 5 孔曲线：孔径 50/23/19/16/0，Q 依次 60/40/30/20/0，P2 按同一二次曲线生成。</summary>
    private static TestRecord Record(
        string recId,
        DateTime time,
        string snapshotJson,
        double qShift = 0,
        double p2Shift = 0,
        double etaShift = 0,
        double vacuumShift = 0)
    {
        double q50 = 60 + qShift, q23 = 40 + qShift, q19 = 30 + qShift, q16 = 20 + qShift;
        var points = new List<LegacyCurvePoint>
        {
            new(50, q50, P2At(q50) + p2Shift, 20 + etaShift),
            new(23, q23, P2At(q23) + p2Shift, 25 + etaShift),
            new(19, q19, P2At(q19) + p2Shift, 30 + etaShift),
            new(16, q16, P2At(q16) + p2Shift, 35 + etaShift),
            new(0, 0, 0, 0)
        };

        return new TestRecord
        {
            RecId = recId,
            Sn = "SN-" + recId,
            ModelName = ModelName,
            LineNum = 1,
            AddTime = time,
            Unit = "L/s",
            Standard = "CN",
            TestValue = "OK",
            TestOpenVac = 2 + vacuumShift,
            TestVacuum1 = 8 + vacuumShift,
            TestVacuum2 = 6 + vacuumShift,
            TestVacuum3 = 10 + vacuumShift,
            TestVacuum = 25 + vacuumShift,
            MaxP2Cal = 210 + p2Shift,
            MaxFlowCal = 65 + qShift,
            CurvePointsJson = LegacyCurveCalculator.SerializePoints(points.OrderByDescending(p => p.HoleSize)),
            SpecSnapshotJson = snapshotJson
        };
    }

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query(DateTime date)
        => new(date.Date, date.Date, null, null, QualityGroupBy.Day);

    // ── 纯计算 ─────────────────────────────────────────────────────────────

    [Fact]
    public void Analyzer_ComputesCurveShapeMetrics()
    {
        // 等腰三角曲线：面积 = 0.5 * Qmax * P2max → 饱满度 50%
        var triangle = new[]
        {
            new LegacyCurvePoint(50, 100, 0, 0),
            new LegacyCurvePoint(23, 50, 100, 0),
            new LegacyCurvePoint(0, 0, 0, 0)
        };
        Assert.Equal(50.0, QualityCurveAnalyzer.ComputeFullnessPercent(triangle)!.Value, 2);

        // 精确二次曲线：R² = 1
        var quadratic = Enumerable.Range(0, 5)
            .Select(i =>
            {
                double q = i * 15;
                return new LegacyCurvePoint(50 - i * 10, q, P2At(q), 0);
            })
            .ToList();
        Assert.Equal(1.0, QualityCurveAnalyzer.ComputeQuadraticR2(quadratic)!.Value, 3);

        // 锯齿状 P2：二次拟合 R² 明显偏低
        var zigzag = new[]
        {
            new LegacyCurvePoint(50, 60, 100, 0),
            new LegacyCurvePoint(23, 40, 400, 0),
            new LegacyCurvePoint(19, 30, 120, 0),
            new LegacyCurvePoint(16, 20, 380, 0),
            new LegacyCurvePoint(0, 0, 0, 0)
        };
        Assert.True(QualityCurveAnalyzer.ComputeQuadraticR2(zigzag)!.Value < QualityCurveKeys.ShapeFitMinR2);
    }

    [Fact]
    public void Analyzer_DetectsFlowOrderViolation_WithTolerance()
    {
        var normal = new[]
        {
            new LegacyCurvePoint(50, 60, 100, 0),
            new LegacyCurvePoint(23, 40, 100, 0),
            new LegacyCurvePoint(16, 20, 100, 0),
            new LegacyCurvePoint(0, 0, 0, 0)
        };
        Assert.Null(QualityCurveAnalyzer.FindFlowOrderViolation(normal));

        var violated = new[]
        {
            new LegacyCurvePoint(50, 60, 100, 0),
            new LegacyCurvePoint(23, 40, 100, 0),
            new LegacyCurvePoint(16, 80, 100, 0),
            new LegacyCurvePoint(0, 0, 0, 0)
        };
        var violation = QualityCurveAnalyzer.FindFlowOrderViolation(violated);
        Assert.NotNull(violation);
        Assert.Equal(16, violation!.Value.LowerHoleMm);
        Assert.Equal(23, violation.Value.HigherHoleMm);
    }

    [Fact]
    public void Analyzer_MapsHolesToStepsAndVacuumColumns()
    {
        var snapshot = SpecSnapshot.TryParse(SnapshotJson())!;
        Assert.Equal(new double[] { 50, 23, 19, 16, 0 }, QualityCurveAnalyzer.ExpectedHoles(snapshot));

        Assert.Equal(TestSteps.Open, QualityCurveAnalyzer.StepForHole(snapshot, 50));
        Assert.Equal(TestSteps.Eta2, QualityCurveAnalyzer.StepForHole(snapshot, 23));
        Assert.Equal(TestSteps.Eta1, QualityCurveAnalyzer.StepForHole(snapshot, 19));
        Assert.Equal(TestSteps.Eta3, QualityCurveAnalyzer.StepForHole(snapshot, 16));
        Assert.Equal(TestSteps.Vac, QualityCurveAnalyzer.StepForHole(snapshot, 0));

        var record = new TestRecord
        {
            TestOpenVac = 2, TestVacuum1 = 8, TestVacuum2 = 6, TestVacuum3 = 10, TestVacuum = 25
        };
        Assert.Equal(2, QualityCurveAnalyzer.VacuumForHole(record, snapshot, 50));
        Assert.Equal(6, QualityCurveAnalyzer.VacuumForHole(record, snapshot, 23));
        Assert.Equal(8, QualityCurveAnalyzer.VacuumForHole(record, snapshot, 19));
        Assert.Equal(10, QualityCurveAnalyzer.VacuumForHole(record, snapshot, 16));
        Assert.Equal(25, QualityCurveAnalyzer.VacuumForHole(record, snapshot, 0));
    }

    // ── 服务：孔位统计、能力与特征 ─────────────────────────────────────────

    [Fact]
    public async Task Build_ComputesHoleStatsHoleCapabilitiesAndCurveFeatures()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string snap = SnapshotJson();
        var records = Enumerable.Range(0, 30)
            .Select(i => Record(
                $"C{i:00}",
                time.AddMinutes(i),
                snap,
                qShift: (i % 5 - 2) * 0.4,
                p2Shift: (i % 3 - 1) * 0.8,
                etaShift: (i % 2) * 0.4,
                vacuumShift: (i % 4 - 2) * 0.5))
            .ToArray();
        await SeedAsync(records);

        var report = await _service.BuildAsync(Query(time.Date));

        Assert.True(report.HasData);
        Assert.True(report.HasCurveData);
        Assert.Equal(30, report.TotalRecords);
        Assert.Equal(30, report.FormalRecords);
        Assert.Equal(0, report.ExcludedNonFormal);
        Assert.Equal(30, report.RecordsWithCurve);
        Assert.Equal(0, report.RecordsWithoutCurve);

        var group = Assert.Single(report.Groups);
        Assert.Equal(ModelName, group.ModelName);
        Assert.Equal("CN", group.Standard);
        Assert.Equal("L/s", group.FlowUnit);
        Assert.Equal("kPa", group.VacuumUnit);
        Assert.Equal(30, group.RecordCount);
        Assert.Equal(30, group.CurveRecordCount);
        Assert.Equal(0, group.NoCurveCount);
        Assert.Equal(0, group.AnomalyTotal);

        // 孔位按孔径降序，5 个孔位；Step 按冻结快照匹配
        Assert.Equal(new double[] { 50, 23, 19, 16, 0 }, group.Holes.Select(h => h.HoleSizeMm).ToArray());
        var hole50 = group.Holes.Single(h => h.HoleSizeMm == 50);
        Assert.Equal(TestSteps.Open, hole50.Step);
        Assert.Equal(30, hole50.Count);
        Assert.Equal(60, hole50.MeanFlow, 0);
        var hole16 = group.Holes.Single(h => h.HoleSizeMm == 16);
        Assert.Equal(TestSteps.Eta3, hole16.Step);
        Assert.Equal(20, hole16.MeanFlow, 0);
        Assert.NotNull(hole16.MeanVacuum);
        Assert.Equal(10, hole16.MeanVacuum!.Value, 0);

        // 孔位分项能力：仅在步骤判定项启用且限值有效时生成
        var openFlow = Assert.Single(group.Capabilities, c =>
            c.HoleSizeMm == 50 && c.MetricKey == QualityCurveKeys.MetricFlow);
        Assert.Equal(40, openFlow.Lsl);
        Assert.Equal(80, openFlow.Usl);
        Assert.Equal("L/s", openFlow.Unit);
        Assert.NotNull(openFlow.Cpk);

        var eta1P2 = Assert.Single(group.Capabilities, c =>
            c.HoleSizeMm == 19 && c.MetricKey == QualityCurveKeys.MetricInletPower);
        Assert.Equal(100, eta1P2.Lsl);
        Assert.Equal(300, eta1P2.Usl);
        Assert.Equal("W", eta1P2.Unit);

        var eta2Eta = Assert.Single(group.Capabilities, c =>
            c.HoleSizeMm == 23 && c.MetricKey == QualityCurveKeys.MetricEfficiency);
        Assert.Equal(15, eta2Eta.Lsl);
        Assert.Equal(65, eta2Eta.Usl);
        Assert.Equal("%", eta2Eta.Unit);

        var closedVacuum = Assert.Single(group.Capabilities, c =>
            c.HoleSizeMm == 0 && c.MetricKey == QualityCurveKeys.MetricVacuum);
        Assert.Equal(15, closedVacuum.Lsl);
        Assert.Equal(40, closedVacuum.Usl);
        Assert.Equal("kPa", closedVacuum.Unit);
        Assert.NotNull(closedVacuum.Cpk);

        // 未判定的项不生成能力行（全开默认不判吸入功率/效率；全闭不判风量）
        Assert.DoesNotContain(group.Capabilities, c =>
            c.HoleSizeMm == 50 && c.MetricKey == QualityCurveKeys.MetricInletPower);
        Assert.DoesNotContain(group.Capabilities, c =>
            c.HoleSizeMm == 0 && c.MetricKey == QualityCurveKeys.MetricFlow);

        // 曲线级特征
        var featureKeys = group.Features.Select(f => f.FeatureKey).ToList();
        Assert.Contains(QualityCurveKeys.FeatureMaxAirPower, featureKeys);
        Assert.Contains(QualityCurveKeys.FeatureMaxFlow, featureKeys);
        Assert.Contains(QualityCurveKeys.FeaturePeakFlow, featureKeys);
        Assert.Contains(QualityCurveKeys.FeaturePeakInletPower, featureKeys);
        Assert.Contains(QualityCurveKeys.FeatureClosedVacuum, featureKeys);
        Assert.Contains(QualityCurveKeys.FeatureFullness, featureKeys);
        Assert.Contains(QualityCurveKeys.FeatureDeviation, featureKeys);

        var maxFlow = group.Features.Single(f => f.FeatureKey == QualityCurveKeys.FeatureMaxFlow);
        Assert.Equal("L/s", maxFlow.Unit);
        Assert.Equal(30, maxFlow.Count);
        Assert.Equal(65.8, maxFlow.Max, 1);
        var closedVac = group.Features.Single(f => f.FeatureKey == QualityCurveKeys.FeatureClosedVacuum);
        Assert.Equal("kPa", closedVac.Unit);
        Assert.Equal(25, closedVac.Mean, 0);
        var fullness = group.Features.Single(f => f.FeatureKey == QualityCurveKeys.FeatureFullness);
        Assert.True(fullness.Mean > 0);
    }

    // ── 服务：异常曲线识别 ─────────────────────────────────────────────────

    [Fact]
    public async Task Build_DetectsAnomalousCurves()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 10; i++)
            records.Add(Record($"N{i:00}", time.AddMinutes(i), snap));

        // 无曲线点
        var noCurve = Record("NOCURVE", time.AddMinutes(20), snap);
        noCurve.CurvePointsJson = string.Empty;
        records.Add(noCurve);

        // 点数不足（2 个点）
        var few = Record("FEW", time.AddMinutes(21), snap);
        few.CurvePointsJson = LegacyCurveCalculator.SerializePoints(new[]
        {
            new LegacyCurvePoint(50, 60, 120, 20),
            new LegacyCurvePoint(0, 0, 0, 0)
        });
        records.Add(few);

        // 缺失孔位：去掉孔径 16 的点
        var missing = Record("MISS", time.AddMinutes(22), snap);
        var missingPoints = LegacyCurveCalculator.DeserializePoints(missing.CurvePointsJson)
            .Where(p => Math.Abs(p.HoleSize - 16) > 0.01)
            .ToArray();
        missing.CurvePointsJson = LegacyCurveCalculator.SerializePoints(missingPoints);
        records.Add(missing);

        // 风量顺序倒挂：小孔 16 的风量 80 超过大孔 23 的 40
        var flowOrder = Record("FLOW", time.AddMinutes(23), snap);
        var flowPoints = LegacyCurveCalculator.DeserializePoints(flowOrder.CurvePointsJson)
            .Select(p => Math.Abs(p.HoleSize - 16) < 0.01 ? p with { TestQ = 80 } : p)
            .ToArray();
        flowOrder.CurvePointsJson = LegacyCurveCalculator.SerializePoints(flowPoints);
        records.Add(flowOrder);

        // 曲线形状异常：锯齿状 P2，R² 低于 0.70
        var shape = Record("SHAPE", time.AddMinutes(24), snap);
        var shapePoints = new[]
        {
            new LegacyCurvePoint(50, 60, 100, 20),
            new LegacyCurvePoint(23, 40, 400, 25),
            new LegacyCurvePoint(19, 30, 120, 30),
            new LegacyCurvePoint(16, 20, 380, 35),
            new LegacyCurvePoint(0, 0, 0, 0)
        };
        shape.CurvePointsJson = LegacyCurveCalculator.SerializePoints(shapePoints);
        records.Add(shape);

        // 偏离组内均值曲线：所有孔位 P2 抬高 150 W
        var deviation = Record("DEV", time.AddMinutes(25), snap, p2Shift: 150);
        records.Add(deviation);

        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(time.Date));
        var group = Assert.Single(report.Groups);

        Assert.Equal(records.Count, group.RecordCount);
        Assert.Equal(1, group.NoCurveCount);
        Assert.Equal(records.Count - 1, group.CurveRecordCount);
        Assert.Equal(1, report.FormalRecords - report.RecordsWithCurve);
        Assert.True(group.AnomalyTotal >= 6);

        Assert.Contains(group.AnomalyCounts, c => c.Kind == QualityCurveKeys.AnomalyNoCurve && c.Count == 1);
        Assert.Contains(group.AnomalyCounts, c => c.Kind == QualityCurveKeys.AnomalyInsufficientPoints);
        Assert.Contains(group.AnomalyCounts, c => c.Kind == QualityCurveKeys.AnomalyMissingHole);
        Assert.Contains(group.AnomalyCounts, c => c.Kind == QualityCurveKeys.AnomalyFlowOrder);
        Assert.Contains(group.AnomalyCounts, c => c.Kind == QualityCurveKeys.AnomalyShapeFit);
        Assert.Contains(group.AnomalyCounts, c => c.Kind == QualityCurveKeys.AnomalyDeviationOutlier);

        Assert.Contains(group.Anomalies, a => a.Kind == QualityCurveKeys.AnomalyNoCurve && a.RecId == "NOCURVE");
        Assert.Contains(group.Anomalies, a => a.Kind == QualityCurveKeys.AnomalyInsufficientPoints && a.RecId == "FEW");
        Assert.Contains(group.Anomalies, a =>
            a.Kind == QualityCurveKeys.AnomalyMissingHole && a.RecId == "MISS" && a.HoleSizeMm == 16);
        Assert.Contains(group.Anomalies, a => a.Kind == QualityCurveKeys.AnomalyFlowOrder && a.RecId == "FLOW");
        Assert.Contains(group.Anomalies, a => a.Kind == QualityCurveKeys.AnomalyShapeFit && a.RecId == "SHAPE");
        Assert.Contains(group.Anomalies, a => a.Kind == QualityCurveKeys.AnomalyDeviationOutlier && a.RecId == "DEV");
        // 正常记录不产生异常
        Assert.DoesNotContain(group.Anomalies, a => a.RecId.StartsWith("N0", StringComparison.Ordinal));
    }

    // ── 服务：分组口径与正式数据 ───────────────────────────────────────────

    [Fact]
    public async Task Build_GroupsBySpecVersion_AndExcludesNonFormalRecords()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string snapA = SnapshotJson();
        string snapB = SnapshotJson(m => m.StepLimits.First(x => x.Step == TestSteps.Open).QHi = 90);

        var sim = Record("SIM-1", time.AddMinutes(5), snapA);
        sim.Sn = "SIM-001";
        var equip = Record("EQ-1", time.AddMinutes(6), snapA);
        equip.TestVerdict = nameof(TestVerdict.EquipmentError);

        await SeedAsync(
            Record("A1", time, snapA),
            Record("A2", time.AddMinutes(1), snapA),
            Record("B1", time.AddMinutes(2), snapB),
            sim,
            equip);

        var report = await _service.BuildAsync(Query(time.Date));

        Assert.Equal(5, report.TotalRecords);
        Assert.Equal(3, report.FormalRecords);
        Assert.Equal(2, report.ExcludedNonFormal);
        Assert.Equal(2, report.Groups.Count);
        Assert.NotEqual(report.Groups[0].SpecVersionKey, report.Groups[1].SpecVersionKey);
        Assert.Equal(new[] { 2, 1 }, report.Groups.Select(g => g.RecordCount).ToArray());
        Assert.Equal(new[] { "v1", "v2" }, report.Groups.Select(g => g.VersionLabel).ToArray());
    }

    [Fact]
    public async Task Build_EmptyRange_ReturnsEmptyReport()
    {
        var report = await _service.BuildAsync(Query(new DateTime(2026, 12, 4)));

        Assert.False(report.HasData);
        Assert.False(report.HasCurveData);
        Assert.Empty(report.Groups);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
