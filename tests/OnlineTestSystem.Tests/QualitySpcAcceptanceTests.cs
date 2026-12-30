using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// SPC 过程监控的**验收标准逐条符合性**测试（任务 16）。
///
/// <para>
/// 与 <see cref="QualitySpcTests"/> 的分工：那边验证「功能存在」（某张图能画出来、
/// 某个指标有值），这边验证「验收标准真的被满足」——即口径正确、数据不串味、
/// 规格限与控制限不混用、每个异常点都能追到原始记录。
/// 两组断言刻意不重叠，避免重复劳动。
/// </para>
///
/// <para>验收标准逐条对应：</para>
/// <list type="bullet">
/// <item>不同机型分别统计 → DifferentModels_AreCountedSeparately</item>
/// <item>不同标准分别统计 → DifferentStandards_AreCountedSeparately</item>
/// <item>不同配方版本可以分别统计 → DifferentRecipeVersions_AreCountedSeparately</item>
/// <item>模拟数据、设备异常数据不混入正式过程能力计算 → SimulationAndEquipmentData_DoNotContaminate</item>
/// <item>样本量不足时显示提示 → InsufficientSamples_AreFlaggedOnEveryAnalysis</item>
/// <item>每个异常点能够下钻到原始测试记录 → EveryViolation_ResolvesToItsSourceRecord</item>
/// </list>
///
/// <para>另外三条针对任务里点名的口径：规格限与统计控制限必须分开、
/// 过程能力表与 SPC 必须用同一份正式数据、趋势预警要在规格内提前报。</para>
/// </summary>
public class QualitySpcAcceptanceTests : IDisposable
{
    private const string ModelA = "ACC-MODEL-A";
    private const string ModelB = "ACC-MODEL-B";

    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly QualitySpcService _spc;
    private readonly QualityStatisticsService _statistics;

    public QualitySpcAcceptanceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_spc_acc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "acc.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _spc = new QualitySpcService(_factory);
        _statistics = new QualityStatisticsService(_factory);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    // ── 夹具 ───────────────────────────────────────────────────────────────

    /// <summary>造一份规格快照；真空规格可调，用于造「同一配方不同版本」。</summary>
    private static string Snapshot(string model, double vacuumLo = 0, double vacuumHi = 50, TestStandard standard = TestStandard.CN)
    {
        var setting = new VacuumModelSetting
        {
            ModelName = model,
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
        string model = ModelA,
        string? snapshotJson = null,
        string? sn = null,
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
            TestQ = 50,
            TestOpenPower = 400,
            TestOpenCurrent = 2,
            TestVacuum = vacuum,
            ExportP = 0,
            ExportEta = "0",
            TestValue = "OK",
            TestVerdict = verdict ?? string.Empty,
            SpecSnapshotJson = snapshotJson ?? Snapshot(model)
        };

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query(string? model = null)
        => new(DateTime.Today.AddDays(-3), DateTime.Today, model);

    private static SpcItemAnalysis ItemOf(SpcGroupAnalysis group, string itemKey)
        => group.Items.Single(i => i.ItemKey == itemKey);

    private static readonly DateTime T0 = DateTime.Today.AddDays(-2).AddHours(8);

    // ── 验收 1：不同机型分别统计 ──────────────────────────────────────────

    [Fact]
    public async Task DifferentModels_AreCountedSeparately()
    {
        var a = new List<TestRecord>();
        var b = new List<TestRecord>();
        for (int i = 0; i < 12; i++)
        {
            a.Add(Record($"A{i:000}", T0.AddMinutes(i), 45 + (i % 3) * 0.1, ModelA));
            b.Add(Record($"B{i:000}", T0.AddMinutes(i), 30 + (i % 4) * 0.1, ModelB));
        }
        await SeedAsync(a.Concat(b).ToArray());

        var report = await _spc.BuildAsync(Query());

        Assert.Equal(2, report.Groups.Count);
        var ga = report.Groups.Single(g => g.ModelName == ModelA);
        var gb = report.Groups.Single(g => g.ModelName == ModelB);

        // 各自只统计自己的记录，样本数不被对方稀释
        Assert.Equal(12, ga.RecordCount);
        Assert.Equal(12, gb.RecordCount);

        // 两机型真空值不同 → 均值必须各自独立，不能串味
        double meanA = ItemOf(ga, "Vacuum").Capability.Mean;
        double meanB = ItemOf(gb, "Vacuum").Capability.Mean;
        Assert.InRange(meanA, 44.9, 45.3);
        Assert.InRange(meanB, 29.9, 30.4);
    }

    // ── 验收 2：不同标准分别统计 ──────────────────────────────────────────

    [Fact]
    public async Task DifferentStandards_AreCountedSeparately()
    {
        var cn = new List<TestRecord>();
        var en = new List<TestRecord>();
        for (int i = 0; i < 12; i++)
        {
            cn.Add(Record($"CN{i:000}", T0.AddMinutes(i), 45, ModelA, Snapshot(ModelA, standard: TestStandard.CN), standard: "CN"));
            // 标准码用规范值：记录字段与配方快照都用 EU（"EN" 是别名，Parse 会归一到 EU）
            en.Add(Record($"EU{i:000}", T0.AddMinutes(i), 30, ModelA, Snapshot(ModelA, standard: TestStandard.EU), standard: "EU"));
        }
        await SeedAsync(cn.Concat(en).ToArray());

        var report = await _spc.BuildAsync(Query());

        Assert.Equal(2, report.Groups.Count);
        Assert.Contains(report.Groups, g => g.Standard == "CN");
        Assert.Contains(report.Groups, g => g.Standard == "EU");

        // 同机型不同标准 → 两个独立分组，各 12 条
        Assert.All(report.Groups, g => Assert.Equal(12, g.RecordCount));
    }

    // ── 验收 3：不同配方版本可以分别统计 ──────────────────────────────────

    [Fact]
    public async Task DifferentRecipeVersions_AreCountedSeparately()
    {
        var old = new List<TestRecord>();
        var neu = new List<TestRecord>();
        for (int i = 0; i < 12; i++)
        {
            // 旧版本：真空规格 0~50；新版本：真空规格 0~80（配方改了）
            old.Add(Record($"V1_{i:000}", T0.AddMinutes(i), 45, ModelA, Snapshot(ModelA, 0, 50)));
            neu.Add(Record($"V2_{i:000}", T0.AddMinutes(i + 60), 45, ModelA, Snapshot(ModelA, 0, 80)));
        }
        await SeedAsync(old.Concat(neu).ToArray());

        var report = await _spc.BuildAsync(Query());

        Assert.Equal(2, report.Groups.Count);
        // 同一机型 + 同一标准，但配方（规格）版本不同 → 拆成两组
        Assert.Equal(2, report.Groups.Count(g => g.ModelName == ModelA && g.Standard == "CN"));
        Assert.Equal(2, report.Groups.Select(g => g.SpecVersionKey).Distinct().Count());

        // 规格限必须来自各自快照，不能都取到同一个版本
        var limits = report.Groups
            .Select(g => (ItemOf(g, "Vacuum").Capability.Usl, ItemOf(g, "Vacuum").Capability.Lsl))
            .OrderBy(x => x.Usl)
            .ToList();
        Assert.Equal(50, limits[0].Usl);
        Assert.Equal(80, limits[1].Usl);

        // 版本标签要能区分两段
        Assert.Equal(2, report.Groups.Select(g => g.VersionLabel).Distinct().Count());
    }

    // ── 验收 4：模拟数据、设备异常数据不混入正式过程能力计算 ───────────────

    [Fact]
    public async Task SimulationAndEquipmentData_DoNotContaminate()
    {
        var clean = new List<TestRecord>();
        var polluted = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
        {
            double v = 45 + Math.Sin(i / 3.0) * 0.4;   // 稳定且有自然波动
            clean.Add(Record($"C{i:000}", T0.AddMinutes(i), v, ModelA));
            polluted.Add(Record($"P{i:000}", T0.AddMinutes(i), v, ModelB));
        }

        // 两条“脏”记录：一段模拟数据、一段设备异常。真值都极端偏离，
        // 只要有一条混进统计，控制限与能力指数必然被拉飞。
        polluted.Add(Record("PSIM", T0.AddMinutes(100), 9999, ModelB, sn: "SIM-0001"));
        polluted.Add(Record("PERR", T0.AddMinutes(101), 8888, ModelB, verdict: nameof(TestVerdict.EquipmentError)));
        await SeedAsync(clean.Concat(polluted).ToArray());

        var report = await _spc.BuildAsync(Query());

        // 剔除计数透明：两条脏数据都被识别并排除
        Assert.Equal(1, report.Scope.ExcludedSimulation);
        Assert.Equal(1, report.Scope.ExcludedEquipment);
        Assert.Equal(82, report.Scope.TotalRecords);   // 40 + 40 正式 + 2 脏
        Assert.Equal(80, report.Scope.FormalRecords);

        var ga = report.Groups.Single(g => g.ModelName == ModelA);
        var gb = report.Groups.Single(g => g.ModelName == ModelB);

        // 关键断言：脏数据不仅没进分组，统计量还必须与干净组**完全一致**
        Assert.Equal(40, ga.RecordCount);
        Assert.Equal(40, gb.RecordCount);

        var capA = ItemOf(ga, "Vacuum").Capability;
        var capB = ItemOf(gb, "Vacuum").Capability;
        Assert.Equal(capA.Mean, capB.Mean, 9);
        Assert.Equal(capA.SigmaWithin, capB.SigmaWithin, 9);
        Assert.Equal(capA.SigmaOverall, capB.SigmaOverall, 9);
        Assert.Equal(capA.Cpk!.Value, capB.Cpk!.Value, 9);
        Assert.Equal(capA.Ppk!.Value, capB.Ppk!.Value, 9);

        // 控制限也必须一致（控制限来自过程自身波动，被污染必然漂移）
        var chartA = ItemOf(ga, "Vacuum").Individual;
        var chartB = ItemOf(gb, "Vacuum").Individual;
        Assert.Equal(chartA.UpperControlLimit, chartB.UpperControlLimit, 9);
        Assert.Equal(chartA.LowerControlLimit, chartB.LowerControlLimit, 9);
        Assert.Equal(chartA.CenterLine, chartB.CenterLine, 9);

        // 没有任何异常点指向那两条脏记录
        Assert.All(report.Groups.SelectMany(g => g.Items.SelectMany(i => i.Violations)),
            v => Assert.DoesNotContain(v.RecId, new[] { "PSIM", "PERR" }));
    }

    // ── 验收 5：样本量不足时显示提示 ──────────────────────────────────────

    [Fact]
    public async Task InsufficientSamples_AreFlaggedOnEveryAnalysis()
    {
        var few = new List<TestRecord>();
        for (int i = 0; i < 5; i++)
            few.Add(Record($"F{i:000}", T0.AddMinutes(i), 45 + i * 0.01, ModelA));
        await SeedAsync(few.ToArray());

        var report = await _spc.BuildAsync(Query());
        var group = report.Groups.Single(g => g.ModelName == ModelA);
        var item = ItemOf(group, "Vacuum");

        // 控制图样本不足
        Assert.Equal(5, item.Individual.SampleCount);
        Assert.False(item.Individual.HasEnoughSamples);
        Assert.Equal(SpcThresholds.MinChartSamples, item.Individual.MinSamples);

        // 过程能力样本不足（推荐 ≥30）
        Assert.False(item.Capability.HasEnoughSamples);
        Assert.Equal(SpcThresholds.RecommendedSamples, item.Capability.RecommendedSamples);

        // 正态性样本不足（≥20）→ 不下结论
        Assert.False(item.Normality.HasEnoughSamples);
        Assert.Equal(SpcNormalityVerdict.NotEvaluated, item.Normality.Verdict);

        // 相关性样本不足
        Assert.All(group.Correlations, c => Assert.False(c.HasEnoughSamples));

        // 结果仍然保留（只是打上“不足”标记），不是静默不给数
        Assert.True(item.Individual.HasPoints);
    }

    // ── 验收 6：每个异常点能够下钻到原始测试记录 ──────────────────────────

    [Fact]
    public async Task EveryViolation_ResolvesToItsSourceRecord()
    {
        var records = new List<TestRecord>();
        for (int i = 0; i < 30; i++)
            records.Add(Record($"N{i:000}", T0.AddMinutes(i), 45 + Math.Sin(i / 2.0) * 0.2, ModelA));
        // 一个极端离群点：必然越过控制限
        records.Add(Record("OUTLIER", T0.AddMinutes(40), 90, ModelA));
        await SeedAsync(records.ToArray());

        var report = await _spc.BuildAsync(Query());
        var group = report.Groups.Single(g => g.ModelName == ModelA);

        var violations = group.Items.SelectMany(i => i.Violations).ToList();
        Assert.NotEmpty(violations);

        await using var db = await _factory.CreateDbContextAsync();
        foreach (var v in violations)
        {
            // 异常点必须带记录号
            Assert.False(string.IsNullOrWhiteSpace(v.RecId));

            // 记录号必须真的能在原始测试记录里找到
            var source = await db.TestRecords.AsNoTracking()
                .FirstOrDefaultAsync(r => r.RecId == v.RecId);
            Assert.NotNull(source);

            // 每条异常都要说清越了哪条限、哪条规则
            Assert.False(string.IsNullOrWhiteSpace(v.RuleKey));
            Assert.False(string.IsNullOrWhiteSpace(v.LimitSide));
            Assert.NotEqual(0, v.Limit);

            if (v.Chart is SpcChartKind.Xbar or SpcChartKind.Range)
            {
                // 子组图的一个点代表一整组：必须给出组内全部记录号，且每条都要能查到
                Assert.NotEmpty(v.RecordIds);
                foreach (var recId in v.RecordIds)
                {
                    var member = await db.TestRecords.AsNoTracking().FirstOrDefaultAsync(r => r.RecId == recId);
                    Assert.NotNull(member);
                }
            }
            else if (v.Chart == SpcChartKind.Individual)
            {
                // I 图的一个点就是一条记录：异常值必须就是那条记录上的实测值，
                // 不能是重算出来的别的量（MR 图是极差、EWMA/CUSUM 是平滑/累积值，另行校验）
                Assert.Equal(source!.TestVacuum, v.Value, 6);
            }
            else
            {
                // MR / EWMA / CUSUM 的纵坐标是图上的量（极差、平滑值、累积值），
                // 但仍必须能追到产生它的原始记录
                Assert.True(v.Value != 0 || v.Chart == SpcChartKind.Cusum);
            }
        }

        // 离群点本身必须被标出来
        Assert.Contains(violations, v => v.RecId == "OUTLIER");
    }

    // ── 口径：规格限与统计控制限必须分开 ─────────────────────────────────

    [Fact]
    public async Task SpecLimits_AreDistinctFromControlLimits()
    {
        // 规格很宽（真空 0~100），过程很稳（45 ± 0.3）→ 控制限必然远窄于规格限
        var records = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
            records.Add(Record($"W{i:000}", T0.AddMinutes(i), 45 + Math.Sin(i / 2.0) * 0.3, ModelA, Snapshot(ModelA, 0, 100)));
        await SeedAsync(records.ToArray());

        var report = await _spc.BuildAsync(Query());
        var item = ItemOf(report.Groups.Single(g => g.ModelName == ModelA), "Vacuum");

        // 规格限来自快照
        Assert.Equal(0, item.Capability.Lsl);
        Assert.Equal(100, item.Capability.Usl);

        // 控制限来自过程自身波动（±3σ），必须比规格限窄得多
        var chart = item.Individual;
        Assert.True(chart.UpperControlLimit < 50, $"UCL 应远小于 USL，实际 {chart.UpperControlLimit}");
        Assert.True(chart.LowerControlLimit > 40, $"LCL 应远大于 LSL，实际 {chart.LowerControlLimit}");
        Assert.True(chart.UpperControlLimit > chart.CenterLine);
        Assert.True(chart.LowerControlLimit < chart.CenterLine);

        // 控制限不越出规格限时就说明过程受控，但能力指数仍按规格限算（很大）
        Assert.True(item.Capability.Cpk > 10);
    }

    [Fact]
    public async Task ControlLimits_DoNotInheritSpecLimits_WhenProcessIsTooWide()
    {
        // 规格窄（真空 37~43），过程很散（40 ± 12 的慢摆动）→ 能力不足（Cp<1），
        // 但控制限仍由过程自身波动决定，不能被规格限拉成 ±3σ 的窄带。
        var records = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
            records.Add(Record($"T{i:000}", T0.AddMinutes(i), 40 + 12 * Math.Sin(i * 0.7), ModelA, Snapshot(ModelA, 37, 43)));
        await SeedAsync(records.ToArray());

        var report = await _spc.BuildAsync(Query());
        var item = ItemOf(report.Groups.Single(g => g.ModelName == ModelA), "Vacuum");

        // 能力不足
        Assert.True(item.Capability.Cp < 1, $"Cp 应小于 1，实际 {item.Capability.Cp}");

        // 控制限仍在规格限之外（过程失控），且不等于规格限
        var chart = item.Individual;
        Assert.True(chart.UpperControlLimit > item.Capability.Usl!.Value,
            $"控制上限应超出规格上限，说明是过程失控而不是规格问题，实际 {chart.UpperControlLimit}");
        Assert.True(chart.LowerControlLimit < item.Capability.Lsl!.Value,
            $"控制下限应低于规格下限，实际 {chart.LowerControlLimit}");
        Assert.NotEqual(item.Capability.Usl!.Value, chart.UpperControlLimit, 6);
        Assert.NotEqual(item.Capability.Lsl!.Value, chart.LowerControlLimit, 6);
    }

    // ── 口径：过程能力表与 SPC 必须用同一份正式数据 ───────────────────────

    [Fact]
    public async Task SpcAndCapabilityTable_ShareTheSameFormalDataScope()
    {
        var records = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
            records.Add(Record($"F{i:000}", T0.AddMinutes(i), 45 + Math.Sin(i / 3.0) * 0.4, ModelA));
        records.Add(Record("FSIM", T0.AddMinutes(100), 9999, ModelA, sn: "SIM-0002"));
        await SeedAsync(records.ToArray());

        var spc = await _spc.BuildAsync(Query());
        var summary = await _statistics.BuildAsync(Query());

        // 能力表不能把模拟数据算进去：总数只认 40 条正式记录
        Assert.Equal(41, spc.Scope.TotalRecords);
        Assert.Equal(40, spc.Scope.FormalRecords);

        var spcCap = ItemOf(spc.Groups.Single(g => g.ModelName == ModelA), "Vacuum").Capability;
        var tableCap = summary.Capability.Single(c => c.ItemKey == "Vacuum");

        // 两处口径必须一致：均值、σ、Cpk、Ppk。
        // 能力表的 σ/均值按 4 位小数落库（展示口径），因此这里比到 4 位小数，
        // 差异只要在展示精度内即可，不要求位级相同。
        Assert.Equal(spcCap.Mean, tableCap.Mean, 3);
        Assert.Equal(spcCap.SigmaWithin, tableCap.SigmaWithin, 4);
        Assert.Equal(spcCap.Cpk!.Value, tableCap.Cpk!.Value, 4);
        Assert.Equal(spcCap.Ppk!.Value, tableCap.Ppk!.Value, 4);
    }

    // ── 口径：趋势预警要在规格内提前报 ───────────────────────────────────

    [Fact]
    public async Task TrendWarning_ReportsDriftThatIsStillWithinSpec()
    {
        // 前 40 件稳定在 45；后 60 件**持续线性下降**到 42（仍在规格 0~50 内）。
        // 必须是真渐变而不是阶跃：趋势预警除了均值偏移，还要求近期窗口斜率同向。
        var records = new List<TestRecord>();
        for (int i = 0; i < 40; i++)
            records.Add(Record($"B{i:000}", T0.AddMinutes(i), 45 + (i % 3) * 0.05, ModelA));
        for (int i = 0; i < 60; i++)
            records.Add(Record($"D{i:000}", T0.AddMinutes(100 + i), 45 - i * 0.05, ModelA));
        await SeedAsync(records.ToArray());

        var report = await _spc.BuildAsync(Query());

        var warning = report.TrendWarnings.SingleOrDefault(w => w.ItemKey == "Vacuum");
        Assert.NotNull(warning);

        Assert.Equal(ModelA, warning!.ModelName);
        Assert.Equal("CN", warning.Standard);
        Assert.True(warning.IsDecreasing);
        Assert.True(warning.StillInSpec, "仍在规格内才是趋势预警（超差属于控制图判异）");
        Assert.True(warning.DeltaPercent < 0, "真空下降应为负向偏移");
        Assert.True(warning.RecentCount > 0 && warning.BaselineCount > 0);
        Assert.False(string.IsNullOrWhiteSpace(warning.SuggestedActionKey));
        Assert.False(string.IsNullOrWhiteSpace(warning.Message));

        // 下降应给出可执行的排查建议键（气路/夹具方向）
        Assert.Contains("Vacuum", warning.SuggestedActionKey, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
