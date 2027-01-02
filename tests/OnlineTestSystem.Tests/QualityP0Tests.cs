using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 质量统计 P0 口径回归：
/// · 规格版本键纳入分步限值/判定项、孔径、标定档、试验电压与稳定参数；
/// · 过程能力/SPC 覆盖全部已判定测量项（含全开/全闭派生量），限值取记录分步快照；
/// · 单边规格能力指数、非正态百分位指数与 95% 置信区间；
/// · SPC 轻量投影与增量分析也包含动态测量项。
/// </summary>
public class QualityP0Tests : IDisposable
{
    private const string ModelName = "P0-MODEL";
    private static readonly CalibrationProfile Profile = new() { ProfileKey = "BoxB" };

    private readonly string _tempDir;
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly QualityStatisticsService _statistics;
    private readonly QualitySpcService _spc;

    public QualityP0Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_qap0_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "qap0.db")}")
            .Options;
        _factory = new TestDbFactory(options);
        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
        _statistics = new QualityStatisticsService(_factory);
        _spc = new QualitySpcService(_factory);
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
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            OpenHosize = 50,
            PHosize = 19,
            PHosize2 = 16,
            PHosize3 = 23,
            CalibrationProfileKey = "BoxB"
        };
        model.EnsureStepLimits();
        mutate?.Invoke(model);
        return model;
    }

    private static string SnapshotJson(
        Action<VacuumModelSetting>? mutate = null,
        double? testVoltage = null,
        CalibrationProfile? profile = null)
        => SpecSnapshot.From(Model(mutate), profile ?? Profile, testVoltageOverride: testVoltage).ToJson();

    private static TestRecord Record(
        string recId,
        DateTime time,
        string snapshotJson,
        double q = 50,
        double openPower = 400,
        double openCurrent = 2,
        double openP2 = 200,
        double openEta = 30,
        double vacuum = 20,
        double vacPower = 100,
        double vacCurrent = 1.5)
        => new()
        {
            RecId = recId,
            Sn = "SN-" + recId,
            ModelName = ModelName,
            LineNum = 1,
            AddTime = time,
            Unit = "L/s",
            Standard = "CN",
            TestQ = q,
            TestOpenPower = openPower,
            TestOpenCurrent = openCurrent,
            TestOpenP2 = openP2,
            TestOpenEta = openEta,
            TestVacuum = vacuum,
            TestVacPower = vacPower,
            TestVacCurrent = vacCurrent,
            ExportP = 0,
            ExportEta = "0",
            TestValue = "OK",
            SpecSnapshotJson = snapshotJson
        };

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query(DateTime date)
        => new(date.Date, date.Date, null, null, QualityGroupBy.Day);

    // ── 1. 规格版本键 ──────────────────────────────────────────────────────

    [Fact]
    public void SpecVersionKey_CoversAllValueAndJudgementAffectingFields()
    {
        string Key(VacuumModelSetting model, double? voltage = null, CalibrationProfile? profile = null)
            => QualitySpecVersion.KeyOf(SpecSnapshot.From(model, profile ?? Profile, testVoltageOverride: voltage));

        var baseline = Key(Model());
        Assert.StartsWith(QualitySpecVersion.Prefix, baseline);

        // 同一判定集合、只是书写顺序/显式默认不同，不应拆成两个版本。
        var same = Model(m =>
        {
            var open = m.StepLimits.First(x => x.Step == TestSteps.Open);
            open.JudgedItems = "Vacuum, Flow, Current, Power";
            m.StepLimits.Reverse();
            m.StepLimits.Add(new ModelStepLimit { Step = "Eta2" }); // 未启用步骤不进入快照
        });
        Assert.Equal(baseline, Key(same));

        // 只改分步限值（全局六项完全不变）
        var stepLimit = Model(m => m.StepLimits.First(x => x.Step == TestSteps.Open).PowerHi = 850);
        Assert.NotEqual(baseline, Key(stepLimit));

        // 只改某步骤的判定项
        var judged = Model(m => m.StepLimits.First(x => x.Step == TestSteps.Open).JudgedItems = "Power,Current,Flow");
        Assert.NotEqual(baseline, Key(judged));

        // 只改孔径
        var hole = Model(m => m.OpenHosize = 48);
        Assert.NotEqual(baseline, Key(hole));

        // 只改试验电压
        Assert.NotEqual(baseline, Key(Model(), voltage: 230));

        // 只改标定档/测试箱
        Assert.NotEqual(baseline, Key(Model(), profile: new CalibrationProfile { ProfileKey = "BoxA" }));

        // 只改自适应稳定判定参数
        var adaptive = Model(m => m.AdaptiveStabilityEnabled = true);
        Assert.NotEqual(baseline, Key(adaptive));
    }

    [Fact]
    public async Task Capability_SplitsGroupsWhenOnlyStepLevelLimitChanges()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        var oldSnap = SnapshotJson(m => m.StepLimits.First(x => x.Step == TestSteps.Open).QHi = 60);
        var newSnap = SnapshotJson(m => m.StepLimits.First(x => x.Step == TestSteps.Open).QHi = 70);

        await SeedAsync(
            Record("O1", time, oldSnap, q: 50),
            Record("O2", time.AddMinutes(1), oldSnap, q: 51),
            Record("N1", time.AddHours(1), newSnap, q: 60),
            Record("N2", time.AddHours(1).AddMinutes(1), newSnap, q: 61));

        var summary = await _statistics.BuildAsync(Query(time.Date));
        var flowRows = summary.Capability
            .Where(x => x.ItemKey == QualityStatisticsKeys.ItemFlow)
            .OrderBy(x => x.SpecFrom)
            .ToList();

        Assert.Equal(2, flowRows.Count);
        Assert.NotEqual(flowRows[0].SpecVersionKey, flowRows[1].SpecVersionKey);
        Assert.Equal(60, flowRows[0].Usl);
        Assert.Equal(70, flowRows[1].Usl);
        Assert.All(flowRows, row => Assert.Equal(2, row.Count));
    }

    // ── 2. 全部已判定测量项（含分步/派生项）───────────────────────────────

    private static Action<VacuumModelSetting> AllJudgedModel() => m =>
    {
        var open = m.StepLimits.First(x => x.Step == TestSteps.Open);
        open.JudgedItems = "Power,Current,Flow,Vacuum,InletPower,InletEfficiency";
        open.P2Lo = 100;
        open.P2Hi = 500;
        open.EfficLo = 10;
        open.EfficHi = 80;

        // 全闭步骤的额定功率限值与全开不同：用于验证能力行取的是记录分步限值。
        var vac = m.StepLimits.First(x => x.Step == TestSteps.Vac);
        vac.PowerLo = 10;
        vac.PowerHi = 500;
    };

    [Fact]
    public async Task Capability_CoversDerivedItemsWithPerStepLimits()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string snap = SnapshotJson(AllJudgedModel());

        var records = Enumerable.Range(0, 30)
            .Select(i => Record(
                $"D{i:00}",
                time.AddMinutes(i),
                snap,
                q: 50 + (i % 2 == 0 ? 0.5 : -0.5),
                openP2: 200 + (i % 5),
                openEta: 30 + (i % 3),
                vacuum: 20 + (i % 4) * 0.2,
                vacPower: 100 + (i % 3),
                vacCurrent: 1.5 + (i % 2) * 0.01))
            .ToArray();
        await SeedAsync(records);

        var summary = await _statistics.BuildAsync(Query(time.Date));

        var openP2 = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemOpenP2);
        Assert.Equal(30, openP2.Count);
        Assert.Equal(100, openP2.Lsl);
        Assert.Equal(500, openP2.Usl);
        Assert.Equal("W", openP2.Unit);
        Assert.NotNull(openP2.Cpk);

        var openEta = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemOpenEta);
        Assert.Equal(10, openEta.Lsl);
        Assert.Equal(80, openEta.Usl);
        Assert.Equal("%", openEta.Unit);

        var vacPower = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemVacPower);
        Assert.Equal(10, vacPower.Lsl);
        Assert.Equal(500, vacPower.Usl);
        Assert.NotEqual(800, vacPower.Usl); // 不是旧的全局 OpenPowerHi

        var openVac = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemOpenVacuum);
        Assert.Equal(30, openVac.Count);
    }

    [Fact]
    public async Task Spc_CoversDerivedItemsWithPerStepLimits()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string snap = SnapshotJson(AllJudgedModel());
        await SeedAsync(Enumerable.Range(0, 30)
            .Select(i => Record(
                $"S{i:00}",
                time.AddMinutes(i),
                snap,
                q: 50 + 0.3 * Math.Sin(i),
                openP2: 200 + (i % 5),
                openEta: 30 + (i % 3),
                vacuum: 20 + 0.2 * Math.Sin(i * 0.7),
                vacPower: 100 + (i % 3),
                vacCurrent: 1.5 + (i % 2) * 0.01))
            .ToArray());

        var report = await _spc.BuildAsync(Query(time.Date));
        var group = Assert.Single(report.Groups);

        var openP2 = Assert.Single(group.Items, x => x.ItemKey == QualityStatisticsKeys.ItemOpenP2);
        Assert.Equal(30, openP2.SampleCount);
        Assert.Equal(100, openP2.Lsl);
        Assert.Equal(500, openP2.Usl);
        Assert.Equal("W", openP2.Unit);
        Assert.True(openP2.Capability.Cp.HasValue);

        var vacPower = Assert.Single(group.Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacPower);
        Assert.Equal(10, vacPower.Lsl);
        Assert.Equal(500, vacPower.Usl);
    }

    [Fact]
    public void SpcIncrementalCandidates_IncludeDerivedItems()
    {
        var time = new DateTime(2026, 12, 4, 8, 0, 0);
        string snap = SnapshotJson(AllJudgedModel());
        var projections = new List<SpcRecordProjection>();
        for (int i = 0; i < 20; i++)
        {
            // 前 19 点稳定在 100±0.2，最后一点跳到 400 → VacPower 的 I 图应越界报警。
            double vacPower = i == 19 ? 400 : 100 + (i % 2 == 0 ? 0.2 : -0.2);
            var record = Record($"A{i:00}", time.AddMinutes(i), snap, vacPower: vacPower, vacuum: 20);
            projections.Add(SpcRecordProjection.FromRecord(record));
        }

        var candidates = SpcIncrementalAnalyzer.BuildCandidates(
            projections,
            new AlertRuleSettings(MinSamples: 10));

        var vacPowerAlert = Assert.Single(candidates, c =>
            c.ItemKey == QualityStatisticsKeys.ItemVacPower && c.RuleKey == QualityAlertRules.BeyondLimits);
        Assert.Equal("W", vacPowerAlert.Unit);
        Assert.NotNull(vacPowerAlert.Value);
        Assert.Equal(400, vacPowerAlert.Value!.Value, 3);
    }

    [Fact]
    public void SpcProjection_StoresDynamicItemDictionary()
    {
        string snap = SnapshotJson(AllJudgedModel());
        var record = Record("P1", new DateTime(2026, 12, 4, 8, 0, 0), snap, vacPower: 123, openP2: 321);

        var projection = SpcRecordProjection.FromRecord(record);

        Assert.True(projection.TryGetItemValue(QualityStatisticsKeys.ItemVacPower, out double vacPower));
        Assert.Equal(123, vacPower);
        Assert.True(projection.TryGetItemValue(QualityStatisticsKeys.ItemOpenP2, out double openP2));
        Assert.Equal(321, openP2);
        Assert.True(projection.TryGetItemValue(QualityStatisticsKeys.ItemVacCurrent, out _));
        // 全闭默认不判风量：仍测量但不进入监控项
        Assert.False(projection.TryGetItemValue(QualityStatisticsKeys.ItemVacQ, out _));
    }

    // ── 3. 单边规格 / 非正态 / 置信区间 / 子组 σ ──────────────────────────

    [Fact]
    public void CapabilityCalculator_SupportsOneSidedLimits()
    {
        var values = new double[] { 10, 10.5, 9.5, 10.2, 9.8, 10.1, 9.9, 10.3, 9.7, 10.0 };

        var upperOnly = QualityCapabilityCalculator.Compute(values, lsl: null, usl: 12);
        Assert.True(upperOnly.HasAnyLimit);
        Assert.Null(upperOnly.Lsl);
        Assert.Equal(12, upperOnly.Usl);
        Assert.NotNull(upperOnly.Cpk);
        Assert.NotNull(upperOnly.Ppk);
        Assert.Null(upperOnly.Cp);
        Assert.Null(upperOnly.Pp);

        var expectedCpk = (12 - values.Average()) / (3 * upperOnly.SigmaWithin);
        Assert.Equal(Math.Round(expectedCpk, 3), upperOnly.Cpk!.Value);

        var lowerOnly = QualityCapabilityCalculator.Compute(values, lsl: 8, usl: null);
        Assert.NotNull(lowerOnly.Cpk);
        Assert.NotNull(lowerOnly.Ppk);
        Assert.Null(lowerOnly.Cp);
        Assert.Null(lowerOnly.Pp);
        var expectedLowerCpk = (values.Average() - 8) / (3 * lowerOnly.SigmaWithin);
        Assert.Equal(Math.Round(expectedLowerCpk, 3), lowerOnly.Cpk!.Value);
    }

    [Fact]
    public void CapabilityCalculator_AddsConfidenceIntervalsAndPercentileIndices()
    {
        var small = new double[] { 10, 10.5, 9.5, 10.2, 9.8, 10.1, 9.9, 10.3, 9.7, 10.0 };
        var normalish = QualityCapabilityCalculator.Compute(small, 8, 12);
        Assert.NotNull(normalish.Cpk);
        Assert.NotNull(normalish.CpkLower);
        Assert.NotNull(normalish.CpkUpper);
        Assert.True(normalish.CpkLower < normalish.Cpk && normalish.Cpk < normalish.CpkUpper);
        Assert.True(normalish.PpkLower < normalish.Ppk && normalish.Ppk < normalish.PpkUpper);
        Assert.Null(normalish.NonNormalPpk); // 样本不足 20，不做百分位补充

        // 指数分布（明显右偏）：AD 判非正态，正态指数仍保留，另给百分位 Ppk/Pp
        var skewed = Enumerable.Range(0, 40)
            .Select(i => 10 + (-Math.Log(1 - (i + 0.5) / 40.0)) * 5)
            .ToArray();
        var result = QualityCapabilityCalculator.Compute(skewed, 0, 60);
        Assert.Equal(SpcNormalityVerdict.NonNormal, result.Normality.Verdict);
        Assert.Equal(CapabilityMethod.NonNormalPercentile, result.Method);
        Assert.True(result.IsNonNormalPercentile);
        Assert.NotNull(result.Cpk); // 原正态口径保持兼容
        Assert.NotNull(result.NonNormalPpk);
        Assert.NotNull(result.NonNormalPp);
        // 非正态百分位指数与正态 Ppk 不是同一口径，不应相等（右偏时尾部更厚）
        Assert.NotEqual(result.Ppk, result.NonNormalPpk);
    }

    [Fact]
    public void CapabilityCalculator_SubgroupSigmaUsesRangeMethod()
    {
        var values = new double[] { 1, 2, 3, 11, 12, 13 };

        double subgroup = QualityCapabilityCalculator.ComputeSigmaWithin(values, CapabilitySigmaMethod.Subgroup, 3);
        // 两个子组 [1,2,3] / [11,12,13] 极差都为 2 → Rbar=2，σ=Rbar/d2(3)=2/1.693
        Assert.Equal(2.0 / 1.693, subgroup, 4);

        double movingRange = QualityCapabilityCalculator.ComputeSigmaWithin(values, CapabilitySigmaMethod.MovingRange);
        Assert.Equal(2.4 / 1.128, movingRange, 4);
        Assert.NotEqual(subgroup, movingRange);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
