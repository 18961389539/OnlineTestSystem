using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// SPC 过程监控服务测试：分组口径、正式数据过滤、控制图、能力/正态性、
/// 相关性、班次对比、趋势预警与异常点下钻。
/// </summary>
public class QualitySpcTests : IDisposable
{
    private const string ModelName = "SPC-MODEL";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualitySpcService _service;
    private readonly QualityStatisticsService _statistics;

    public QualitySpcTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_spc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "spc.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _service = new QualitySpcService(_factory);
        _statistics = new QualityStatisticsService(_factory);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────

    private static string SnapshotJson(
        string model = ModelName,
        double vacuumLo = 0,
        double vacuumHi = 50,
        double qLo = 40,
        double qHi = 60,
        TestStandard standard = TestStandard.CN)
    {
        var setting = new VacuumModelSetting
        {
            ModelName = model,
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
            VacuumLo = vacuumLo,
            VacuumHi = vacuumHi,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            Standard = standard
        };

        return SpecSnapshot.From(setting, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
    }

    private static TestRecord Record(
        string recId,
        DateTime time,
        double vacuum,
        double q = 50,
        double power = 400,
        double current = 2,
        string model = ModelName,
        string? snapshotJson = null,
        string? sn = null,
        string testValue = "OK",
        string? verdict = null,
        string? standard = null)
        => new()
        {
            RecId = recId,
            Sn = sn ?? "SN-" + recId,
            ModelName = model,
            LineNum = 1,
            AddTime = time,
            Unit = "L/s",
            Standard = standard ?? "CN",
            TestQ = q,
            TestOpenPower = power,
            TestOpenCurrent = current,
            TestVacuum = vacuum,
            ExportP = 0,
            ExportEta = "0",
            TestValue = testValue,
            TestVerdict = verdict ?? string.Empty,
            SpecSnapshotJson = snapshotJson ?? SnapshotJson(model)
        };

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query(DateTime from, DateTime to, string? model = null)
        => new(from, to, model, null, QualityGroupBy.Day);

    private static DateTime BaseTime => new(2026, 12, 1, 8, 0, 0);

    private static double Controlled(int i, double center = 20, double amplitude = 0.4)
        => center + amplitude * Math.Sin(i * 1.3);

    // ── 分组口径 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Report_GroupsByModelStandardAndSpecVersion()
    {
        var t = BaseTime;
        var snapA1 = SnapshotJson("A", vacuumHi: 50);
        var snapA2 = SnapshotJson("A", vacuumHi: 55);
        var snapEu = SnapshotJson("A", vacuumHi: 50, standard: TestStandard.EU);
        var snapB = SnapshotJson("B", vacuumHi: 50);

        var records = new List<TestRecord>();
        for (int i = 0; i < 3; i++)
        {
            records.Add(Record($"A1-{i}", t.AddMinutes(i), Controlled(i), model: "A", snapshotJson: snapA1));
            records.Add(Record($"A2-{i}", t.AddMinutes(10 + i), Controlled(i), model: "A", snapshotJson: snapA2));
            records.Add(Record($"AE-{i}", t.AddMinutes(20 + i), Controlled(i), model: "A", snapshotJson: snapEu, standard: "EU"));
            records.Add(Record($"B1-{i}", t.AddMinutes(30 + i), Controlled(i), model: "B", snapshotJson: snapB));
        }
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.Equal(4, report.Groups.Count);
        Assert.Equal(12, report.Scope.FormalRecords);

        var aCn = report.Groups.Where(x => x.ModelName == "A" && x.Standard == "CN").ToList();
        Assert.Equal(2, aCn.Count);
        Assert.Equal(new[] { "v1", "v2" }, aCn.Select(x => x.VersionLabel).ToArray());
        Assert.NotEqual(aCn[0].SpecVersionKey, aCn[1].SpecVersionKey);
        Assert.All(aCn, g => Assert.Equal(3, g.RecordCount));

        var aEu = Assert.Single(report.Groups, x => x.ModelName == "A" && x.Standard == "EU");
        Assert.Equal("v1", aEu.VersionLabel);
        Assert.Equal(3, aEu.RecordCount);

        var bCn = Assert.Single(report.Groups, x => x.ModelName == "B");
        Assert.Equal(3, bCn.RecordCount);
        Assert.Equal("v1", bCn.VersionLabel);
        Assert.Equal(4, report.Groups.Select(x => x.GroupKey).Distinct().Count());
    }

    // ── 正式过程数据过滤 ───────────────────────────────────────────────────

    [Fact]
    public async Task Report_ExcludesSimulationEquipmentAndInvalidRecords()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 30; i++)
            records.Add(Record($"OK-{i}", t.AddMinutes(i), Controlled(i), snapshotJson: snap));

        // 模拟：SIM- 前缀、Mock 环境策略
        for (int i = 0; i < 3; i++)
            records.Add(Record($"SIM-{i}", t.AddMinutes(40 + i), 45, sn: $"SIM-X-{i}", snapshotJson: snap));
        var mockSnap = SpecSnapshot.TryParse(snap)!;
        mockSnap.EnvironmentPolicy = nameof(EnvironmentPolicy.Simulation);
        records.Add(Record("MOCK-1", t.AddMinutes(50), 45, snapshotJson: mockSnap.ToJson()));
        var mockQuality = SpecSnapshot.TryParse(snap)!;
        mockQuality.EnvironmentQuality = nameof(EnvironmentDataQuality.Mock);
        records.Add(Record("MOCK-2", t.AddMinutes(51), 45, snapshotJson: mockQuality.ToJson()));

        // 设备异常：EquipmentError；无效：Invalid / Incomplete
        for (int i = 0; i < 3; i++)
            records.Add(Record($"EQ-{i}", t.AddMinutes(60 + i), 2, verdict: nameof(TestVerdict.EquipmentError), snapshotJson: snap));
        records.Add(Record("INV-1", t.AddMinutes(70), 2, verdict: nameof(TestVerdict.Invalid), snapshotJson: snap));
        records.Add(Record("INC-1", t.AddMinutes(71), 2, verdict: nameof(TestVerdict.Incomplete), snapshotJson: snap));

        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));

        Assert.Equal(40, report.Scope.TotalRecords);
        Assert.Equal(30, report.Scope.FormalRecords);
        Assert.Equal(5, report.Scope.ExcludedSimulation);
        Assert.Equal(3, report.Scope.ExcludedEquipment);
        Assert.Equal(2, report.Scope.ExcludedInvalid);
        Assert.Equal(10, report.Scope.ExcludedTotal);

        var group = Assert.Single(report.Groups);
        Assert.Equal(30, group.RecordCount);
        var item = Assert.Single(group.Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);
        Assert.Equal(30, item.SampleCount);
        Assert.Equal(30, item.Capability.Count);
        Assert.InRange(item.Capability.Mean, 19.7, 20.3);
    }

    [Fact]
    public async Task StatisticsService_CapabilityAlsoExcludesNonFormalRecords()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 30; i++)
            records.Add(Record($"OK-{i}", t.AddMinutes(i), Controlled(i), snapshotJson: snap));
        for (int i = 0; i < 5; i++)
            records.Add(Record($"EQ-{i}", t.AddMinutes(40 + i), 48, verdict: nameof(TestVerdict.EquipmentError), snapshotJson: snap));
        for (int i = 0; i < 5; i++)
            records.Add(Record($"SIM-{i}", t.AddMinutes(50 + i), 1, sn: $"SIM-T-{i}", snapshotJson: snap));
        await SeedAsync(records.ToArray());

        var summary = await _statistics.BuildAsync(Query(t.Date, t.Date));
        var vacuum = Assert.Single(summary.Capability, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);
        Assert.Equal(30, vacuum.Count);
        Assert.True(vacuum.EnoughSamples);
        Assert.InRange(vacuum.Mean, 19.7, 20.3);
    }

    // ── 异常点与下钻 ───────────────────────────────────────────────────────

    [Fact]
    public async Task Charts_FlagOutlier_AndCarryRecordIdForDrilldown()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 30; i++)
            records.Add(Record($"R-{i}", t.AddMinutes(i), Controlled(i), snapshotJson: snap));
        records.Add(Record("OUTLIER", t.AddMinutes(31), 45, snapshotJson: snap));
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var item = Assert.Single(Assert.Single(report.Groups).Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);

        var violation = Assert.Single(item.Violations, x => x.Chart == SpcChartKind.Individual && x.RecId == "OUTLIER");
        Assert.Equal(SpcRuleKeys.BeyondLimits, violation.RuleKey);
        Assert.Equal("UCL", violation.LimitSide);
        Assert.Equal(45, violation.Value, 3);
        Assert.Contains("OUTLIER", item.Individual.Points.Single(p => p.IsViolation && p.RuleKey == SpcRuleKeys.BeyondLimits).RecId);

        // 该异常点确实能通过记录号在历史查询中精确命中原始记录
        var repo = new OnlineTestRepository(_factory);
        var page = await repo.QueryRecordsPageAsync(new HistoryRecordQuery(
            FromInclusive: t.Date,
            ToExclusive: t.Date.AddDays(1),
            ModelName: ModelName,
            RecId: "OUTLIER"), maxRows: 20, skipRows: 0);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal("OUTLIER", Assert.Single(page.Records).RecId);

        // 规格限（0~50）与控制限（过程自身波动）必须分开：控制限远窄于规格限
        Assert.Equal(0, item.Lsl);
        Assert.Equal(50, item.Usl);
        Assert.True(item.Individual.UpperControlLimit < item.Usl);
        Assert.True(item.Individual.LowerControlLimit > item.Lsl);
    }

    [Fact]
    public async Task XbarRangeChart_UsesSubgroupsAndReportsInsufficientSamples()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 50; i++)
            records.Add(Record($"R-{i}", t.AddMinutes(i), Controlled(i), snapshotJson: snap));
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var item = Assert.Single(Assert.Single(report.Groups).Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);

        var xbar = Assert.IsType<SpcControlSeries>(item.Xbar);
        var range = Assert.IsType<SpcControlSeries>(item.Range);
        Assert.Equal(10, xbar.Points.Count);
        Assert.Equal(5, xbar.SubgroupSize);
        Assert.True(xbar.HasEnoughSamples);
        Assert.True(range.HasEnoughSamples);
        Assert.Equal(10, range.Points.Count);
        Assert.All(xbar.Points, p => Assert.Equal(5, p.RecordIds.Count));
        Assert.True(xbar.UpperControlLimit > xbar.CenterLine);
        Assert.True(xbar.LowerControlLimit < xbar.CenterLine);
        Assert.True(range.UpperControlLimit > range.CenterLine);

        // 只有 3 个子组（15 件）时：仍出图但明确标记样本不足（至少 4 组 × 5 件）
        await using (var db = await _factory.CreateDbContextAsync())
        {
            db.TestRecords.RemoveRange(db.TestRecords);
            await db.SaveChangesAsync();
        }
        var small = Enumerable.Range(0, 15)
            .Select(i => Record($"S-{i}", t.AddMinutes(i), Controlled(i), snapshotJson: snap))
            .ToArray();
        await SeedAsync(small);

        var smallReport = await _service.BuildAsync(Query(t.Date, t.Date));
        var smallItem = Assert.Single(Assert.Single(smallReport.Groups).Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);
        Assert.NotNull(smallItem.Xbar);
        Assert.False(smallItem.Xbar!.HasEnoughSamples);
        Assert.Equal(20, smallItem.Xbar.MinSamples);
        Assert.Equal(3, smallItem.Xbar.Points.Count);
    }

    [Fact]
    public async Task EwmaAndCusum_DetectSmallPersistentShift()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 30; i++)
            records.Add(Record($"R-{i}", t.AddMinutes(i), 20 + (i % 2 == 0 ? 0.2 : -0.2), snapshotJson: snap));
        for (int i = 0; i < 8; i++)
            records.Add(Record($"SHIFT-{i}", t.AddMinutes(30 + i), 21.2, snapshotJson: snap));
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var item = Assert.Single(Assert.Single(report.Groups).Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);

        Assert.True(item.Ewma.HasEnoughSamples);
        Assert.True(item.Cusum.HasEnoughSamples);
        Assert.Contains(item.Violations, x => x.Chart == SpcChartKind.Ewma && x.RecId.StartsWith("SHIFT-"));
        Assert.Contains(item.Violations, x => x.Chart == SpcChartKind.Cusum && x.RecId.StartsWith("SHIFT-"));
        Assert.Equal(SpcRuleKeys.Ewma, item.Violations.First(x => x.Chart == SpcChartKind.Ewma).RuleKey);
        Assert.Equal(SpcRuleKeys.Cusum, item.Violations.First(x => x.Chart == SpcChartKind.Cusum).RuleKey);
        // EWMA 控制限取稳态 ±Lσ√(λ/(2−λ))，与判异同限
        Assert.True(item.Ewma.UpperControlLimit > item.Ewma.CenterLine);
        Assert.True(item.Ewma.LowerControlLimit < item.Ewma.CenterLine);
    }

    // ── 能力、正态性、相关性 ───────────────────────────────────────────────

    [Fact]
    public async Task Normality_ClassifiesNormalAndSkewedSamples()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var random = new Random(20261230);
        var records = new List<TestRecord>();

        // 正态样本：30 件
        for (int i = 0; i < 30; i++)
        {
            double g = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            records.Add(Record($"N-{i}", t.AddMinutes(i), 25 + g, snapshotJson: snap));
        }
        // 偏态样本（指数分布）：另一个配方版本（改限值）
        var snapSkew = SnapshotJson(vacuumHi: 60);
        for (int i = 0; i < 40; i++)
        {
            double u = (i + 0.5) / 40.0;
            double exp = -Math.Log(1 - u);
            records.Add(Record($"E-{i}", t.AddMinutes(100 + i), 10 + exp * 5, snapshotJson: snapSkew));
        }
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var groups = report.Groups.Where(x => x.ModelName == ModelName).ToList();
        Assert.Equal(2, groups.Count);

        var normalItem = Assert.Single(groups[0].Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);
        Assert.True(normalItem.Normality.HasEnoughSamples);
        Assert.Equal(SpcNormalityVerdict.Normal, normalItem.Normality.Verdict);
        Assert.True(normalItem.Normality.PValue >= 0.05);

        var skewedItem = Assert.Single(groups[1].Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);
        Assert.True(skewedItem.Normality.HasEnoughSamples);
        Assert.Equal(SpcNormalityVerdict.NonNormal, skewedItem.Normality.Verdict);
        Assert.True(skewedItem.Normality.PValue < 0.01);
        Assert.True(skewedItem.Normality.Skewness > 0.5);
    }

    [Fact]
    public async Task Correlations_ComputePowerVacuumFlowPairs()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 30; i++)
        {
            double power = 400 + i * 2.0;
            double vacuum = 10 + i * 0.1;
            double flow = 50 + (i % 2 == 0 ? 1.5 : -1.5);
            records.Add(Record($"R-{i}", t.AddMinutes(i), vacuum, q: flow, power: power, snapshotJson: snap));
        }
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var group = Assert.Single(report.Groups);

        var powerVacuum = Assert.Single(group.Correlations,
            x => x.ItemA == QualityStatisticsKeys.ItemPower && x.ItemB == QualityStatisticsKeys.ItemVacuum);
        Assert.Equal(30, powerVacuum.SampleCount);
        Assert.True(powerVacuum.HasEnoughSamples);
        Assert.NotNull(powerVacuum.PearsonR);
        Assert.True(powerVacuum.PearsonR > 0.999);
        Assert.True(powerVacuum.PValue < 0.001);

        Assert.Contains(group.Correlations, x =>
            x.ItemA == QualityStatisticsKeys.ItemPower && x.ItemB == QualityStatisticsKeys.ItemFlow);
        Assert.Contains(group.Correlations, x =>
            x.ItemA == QualityStatisticsKeys.ItemVacuum && x.ItemB == QualityStatisticsKeys.ItemFlow);
        var powerFlow = group.Correlations.Single(x =>
            x.ItemA == QualityStatisticsKeys.ItemPower && x.ItemB == QualityStatisticsKeys.ItemFlow);
        Assert.True(Math.Abs(powerFlow.PearsonR ?? 0) < 0.5);
    }

    // ── 班次对比 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ShiftComparison_ReportsDayNightMeansAndDelta()
    {
        var t = BaseTime.Date;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 20; i++)
            records.Add(Record($"D-{i}", t.AddHours(9).AddMinutes(i), 20 + (i % 2 == 0 ? 0.1 : -0.1), snapshotJson: snap));
        for (int i = 0; i < 20; i++)
            records.Add(Record($"N-{i}", t.AddHours(21).AddMinutes(i), 22 + (i % 2 == 0 ? 0.1 : -0.1), snapshotJson: snap));
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t, t));
        var shifts = Assert.Single(report.Groups).Shifts;

        Assert.Equal(2, shifts.Rows.Count);
        Assert.Equal("Day", shifts.Rows[0].ShiftKey);
        Assert.Equal("Night", shifts.Rows[1].ShiftKey);
        Assert.Equal(20, shifts.Rows[0].Total);
        Assert.Equal(20, shifts.Rows[1].Total);
        Assert.Equal(100, shifts.Rows[0].YieldPercent);

        var delta = Assert.Single(shifts.Deltas, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);
        Assert.Equal(20, delta.DayMean!.Value, 2);
        Assert.Equal(22, delta.NightMean!.Value, 2);
        Assert.Equal(4.0, delta.DeltaPercentOfWidth!.Value, 1);
    }

    // ── 趋势预警 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TrendWarning_FlagsGradualVacuumDropWithinSpec()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        // 基线 30 件：19.8 ~ 20.2（均值 20）
        for (int i = 0; i < 30; i++)
            records.Add(Record($"B-{i}", t.AddMinutes(i), 20 + (i % 2 == 0 ? 0.2 : -0.2), snapshotJson: snap));
        // 最近 50 件：19.8 线性降到 15.0 -> 均值约 17.4，下降约 13%，但全部仍在规格 0~50 内
        for (int i = 0; i < 50; i++)
        {
            double value = 19.8 - i * (4.8 / 49.0);
            records.Add(Record($"R-{i}", t.AddMinutes(30 + i), value, snapshotJson: snap));
        }
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var warning = Assert.Single(report.TrendWarnings);

        Assert.Equal(ModelName, warning.ModelName);
        Assert.Equal("CN", warning.Standard);
        Assert.Equal(QualityStatisticsKeys.ItemVacuum, warning.ItemKey);
        Assert.Equal("QaSpcCauseVacuumDown", warning.SuggestedActionKey);
        Assert.True(warning.IsDecreasing);
        Assert.True(warning.StillInSpec);
        Assert.Equal(50, warning.RecentCount);
        Assert.Equal(30, warning.BaselineCount);
        Assert.Equal(80, warning.TotalCount);
        Assert.True(warning.DeltaPercent <= -10);
        Assert.Contains("still within spec", warning.Message);
    }

    [Fact]
    public async Task TrendWarning_NotRaisedForStableProcess()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = new List<TestRecord>();
        for (int i = 0; i < 80; i++)
            records.Add(Record($"R-{i}", t.AddMinutes(i), 20 + 0.3 * Math.Sin(i * 1.3), snapshotJson: snap));
        await SeedAsync(records.ToArray());

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        Assert.Empty(report.TrendWarnings);
    }

    // ── 样本量提示 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task SampleSize_FlagsInsufficientSamplesOnAllAnalyses()
    {
        var t = BaseTime;
        var snap = SnapshotJson();
        var records = Enumerable.Range(0, 8)
            .Select(i => Record($"S-{i}", t.AddMinutes(i), Controlled(i), snapshotJson: snap))
            .ToArray();
        await SeedAsync(records);

        var report = await _service.BuildAsync(Query(t.Date, t.Date));
        var item = Assert.Single(Assert.Single(report.Groups).Items, x => x.ItemKey == QualityStatisticsKeys.ItemVacuum);

        Assert.False(item.Capability.HasEnoughSamples);
        Assert.Equal(SpcThresholds.RecommendedSamples, item.Capability.RecommendedSamples);
        Assert.False(item.Individual.HasEnoughSamples);
        Assert.Equal(SpcThresholds.MinChartSamples, item.Individual.MinSamples);
        Assert.False(item.Ewma.HasEnoughSamples);
        Assert.False(item.Cusum.HasEnoughSamples);
        Assert.False(item.Normality.HasEnoughSamples);
        Assert.Equal(SpcNormalityVerdict.NotEvaluated, item.Normality.Verdict);
        Assert.NotNull(item.Xbar);
        Assert.False(item.Xbar!.HasEnoughSamples);
        Assert.Single(item.Xbar.Points); // 8 件只能组成 1 个完整子组（尾组 3 件舍去）
        Assert.NotNull(item.Range);
        Assert.Single(item.Range!.Points);

        Assert.True(item.Capability.Cp.HasValue);
        Assert.True(item.Capability.Cpk.HasValue);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken ct = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
