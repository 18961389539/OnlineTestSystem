using System.IO;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// SPC 报告导出回归：过程监控的结论必须能带走。
///
/// <para>
/// 导出内容要遵守与界面一致的口径：规格限（LSL/USL）与统计控制限（LCL/CL/UCL）
/// 分列在不同段落，绝不互相替代；异常点带原始记录号；被剔除的数据不出现在任何统计行里。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class QualitySpcExportTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public QualitySpcExportTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_spc_export_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "spc_export.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
    }

    private static string Snapshot(double vacuumLo = 0, double vacuumHi = 50)
    {
        var setting = new VacuumModelSetting
        {
            ModelName = "EXP-MODEL",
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
            Standard = TestStandard.CN
        };
        return SpecSnapshot.From(setting, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
    }

    private static TestRecord Record(string recId, DateTime time, double vacuum, string? snapshot = null, string? sn = null)
        => new()
        {
            RecId = recId,
            Sn = sn ?? "SN-" + recId,
            ModelName = "EXP-MODEL",
            LineNum = 1,
            AddTime = time,
            Unit = "L/s",
            Standard = "CN",
            TestQ = 50,
            TestOpenPower = 400,
            TestOpenCurrent = 2,
            TestVacuum = vacuum,
            ExportP = 0,
            ExportEta = "0",
            TestValue = "OK",
            SpecSnapshotJson = snapshot ?? Snapshot()
        };

    private async Task SeedAsync(params TestRecord[] records)
    {
        await using var db = await _factory.CreateDbContextAsync();
        db.TestRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static QualityQuery Query()
        => new(DateTime.Today.AddDays(-3), DateTime.Today);

    [Fact]
    public Task ExportCsv_ContainsScopeGroupsCapabilityControlLimitsAndViolations()
        => _ui.RunAsync(async () =>
        {
            var t0 = DateTime.Today.AddDays(-2).AddHours(8);
            var records = new List<TestRecord>();
            for (int i = 0; i < 40; i++)
                records.Add(Record($"E{i:000}", t0.AddMinutes(i), 45 + Math.Sin(i / 2.0) * 0.3));
            records.Add(Record("EOUT", t0.AddMinutes(50), 90));          // 必然越限
            records.Add(Record("ESIM", t0.AddMinutes(60), 9999, sn: "SIM-EXPORT")); // 模拟数据，必须被剔除
            await SeedAsync(records.ToArray());

            var service = new QualitySpcService(_factory);
            var report = await service.BuildAsync(Query());
            var vm = new QualitySpcViewModel(service);
            string csv = vm.BuildSpcCsv(report);

            // 口径行：正式样本 40（41 条记录里剔除 1 条模拟）
            Assert.Contains(Loc.T("QaSpcCsvFormalSamples", "Formal samples"), csv);
            Assert.Contains(Loc.T("QaSpcCsvExcludedSimulation", "simulation"), csv);

            // 分组段
            Assert.Contains(Loc.T("QaSpcCsvSectionGroups", "Statistical groups"), csv);
            Assert.Contains("EXP-MODEL", csv);

            // 过程能力段：规格限 + 四个指数
            Assert.Contains(Loc.T("QaSpcCsvSectionCapability", "Process capability"), csv);
            Assert.Contains("Cp", csv);
            Assert.Contains("Cpk", csv);
            Assert.Contains("Pp", csv);
            Assert.Contains("Ppk", csv);

            // 控制限段：与规格限分开成段
            Assert.Contains(Loc.T("QaSpcCsvSectionControl", "Statistical control limits"), csv);
            Assert.Contains("CL", csv);
            Assert.Contains("UCL", csv);
            Assert.Contains("LCL", csv);

            // 异常点段带原始记录号；被剔除的模拟数据不得出现
            Assert.Contains(Loc.T("QaSpcCsvSectionViolations", "Out-of-control points"), csv);
            Assert.Contains("EOUT", csv);
            Assert.DoesNotContain("ESIM", csv);

            // 段落标题用本地化文案，且各段都在
            Assert.Contains(Loc.T("QaSpcCsvTitle", "SPC process monitoring"), csv);
        });

    [Fact]
    public Task ExportCsv_WritesBlankSpecLimitsWhenSnapshotMissing()
        => _ui.RunAsync(async () =>
        {
            var t0 = DateTime.Today.AddDays(-2).AddHours(8);
            var records = new List<TestRecord>();
            for (int i = 0; i < 12; i++)
            {
                // 快照存在、但这一项没有限值（0~0 视为未定义）→ 能力指数无从算起，
                // LSL/USL 必须是空值，不能写成 0（0 会被误读成「规格下限是 0」）
                records.Add(Record($"N{i:000}", t0.AddMinutes(i), 45, snapshot: Snapshot(0, 0)));
            }
            await SeedAsync(records.ToArray());

            var service = new QualitySpcService(_factory);
            var report = await service.BuildAsync(Query());
            var vm = new QualitySpcViewModel(service);
            string csv = vm.BuildSpcCsv(report);

            // 能力段的 LSL/USL 必须留空，不能写成 0（0 会被误读成「规格下限是 0」）
            var lines = csv.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            int headerIndex = Array.FindIndex(lines, l => l.Contains(Loc.T("QaSpcCsvSectionCapability", "Process capability")));
            Assert.True(headerIndex >= 0, "应存在过程能力段落");
            int columnHeader = headerIndex + 1;
            Assert.Contains("LSL", lines[columnHeader]);
            Assert.Contains("USL", lines[columnHeader]);

            int lslIndex = Array.IndexOf(lines[columnHeader].Split(','), "LSL");
            int uslIndex = Array.IndexOf(lines[columnHeader].Split(','), "USL");
            Assert.True(lslIndex > 0 && uslIndex > lslIndex);

            var dataLine = lines.Skip(columnHeader + 1).First(l => l.Contains("Vacuum"));
            var cells = dataLine.Split(',');
            Assert.True(cells.Length > uslIndex,
                $"能力行应有 {uslIndex + 1} 列，实际 {cells.Length} 列：{dataLine} || 表头：{lines[columnHeader]}");
            Assert.Equal(string.Empty, cells[lslIndex]);
            Assert.Equal(string.Empty, cells[uslIndex]);
        });

    [Fact]
    public Task ExportCsvCommand_WritesFileToDisk()
        => _ui.RunAsync(async () =>
        {
            var t0 = DateTime.Today.AddDays(-2).AddHours(8);
            var records = new List<TestRecord>();
            for (int i = 0; i < 12; i++)
                records.Add(Record($"C{i:000}", t0.AddMinutes(i), 45));
            await SeedAsync(records.ToArray());

            var service = new QualitySpcService(_factory);
            var vm = new QualitySpcViewModel(service);
            vm.Invalidate(Query());
            await vm.EnsureLoadedAsync();
            Assert.True(vm.HasData);

            string dir = Path.Combine(_tempDir, "Exports");
            vm.ExportDirectoryOverride = dir;
            vm.ExportCsvCommand.Execute(null);

            string[] files = Directory.Exists(Path.Combine(dir, "Quality"))
                ? Directory.GetFiles(Path.Combine(dir, "Quality"), "QualitySpc_*.csv")
                : Array.Empty<string>();
            Assert.Single(files);

            string content = File.ReadAllText(files[0], Encoding.UTF8);
            Assert.Contains("EXP-MODEL", content);
            Assert.Contains(Loc.T("QaSpcCsvTitle", "SPC process monitoring"), content);
        });

    [Fact]
    public Task ExportCsv_WritesBlankForNonFiniteValues()
        => _ui.RunAsync(async () =>
        {
            // 服务层已把 σ=0 之类的退化情形挡在门外（能力指数直接给 null），
            // 但导出层是最后一道关口：万一将来有指标算出 NaN/±Infinity，
            // 也不能把它们写进 CSV——下游会当成文本 "NaN" 参与统计。
            var report = ReportWithNonFiniteValues();
            var vm = new QualitySpcViewModel(new QualitySpcService(_factory));
            string csv = vm.BuildSpcCsv(report);

            Assert.DoesNotContain("NaN", csv);
            Assert.DoesNotContain("Infinity", csv);

            var lines = csv.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            int capabilityHeader = Array.FindIndex(lines, l => l.Contains(Loc.T("QaSpcCsvSectionCapability", "Process capability")));
            Assert.True(capabilityHeader >= 0, "应存在过程能力段落");
            int columnHeader = capabilityHeader + 1;
            var headerCells = lines[columnHeader].Split(',');
            int cpIndex = Array.IndexOf(headerCells, "Cp");
            int cpkIndex = Array.IndexOf(headerCells, "Cpk");
            Assert.True(cpIndex > 0 && cpkIndex > cpIndex);

            var dataLine = lines.Skip(columnHeader + 1).First(l => l.Contains("Vacuum"));
            var cells = dataLine.Split(',');
            Assert.Equal(string.Empty, cells[cpIndex]);
            Assert.Equal(string.Empty, cells[cpkIndex]);
        });

    /// <summary>构造一份含 NaN / ±Infinity 的报告：能力指数与控制限都是退化值。</summary>
    private static SpcReport ReportWithNonFiniteValues()
    {
        var capability = new SpcCapabilitySummary(
            Count: 12,
            Mean: 45,
            SigmaWithin: 0,
            SigmaOverall: 0,
            Lsl: 0,
            Usl: 50,
            Cp: double.NaN,
            Cpk: double.PositiveInfinity,
            Pp: double.NaN,
            Ppk: double.NegativeInfinity,
            HasSpecLimits: true,
            HasEnoughSamples: true,
            RecommendedSamples: 30);

        var normality = new SpcNormalitySummary(
            SampleCount: 12,
            Skewness: 0,
            ExcessKurtosis: 0,
            AdStatistic: double.NaN,
            PValue: double.NaN,
            Verdict: SpcNormalityVerdict.NotEvaluated,
            HasEnoughSamples: false,
            MinSamples: 20);

        SpcControlSeries Series(SpcChartKind kind, string key, double center, double ucl, double lcl)
            => new(kind, key, 12, 1, center, ucl, lcl, false, 10, Array.Empty<SpcPlotPoint>());

        var item = new SpcItemAnalysis(
            ItemKey: "Vacuum",
            Unit: "L/s",
            SampleCount: 12,
            Lsl: 0,
            Usl: 50,
            Capability: capability,
            Normality: normality,
            Individual: Series(SpcChartKind.Individual, "I", 45, double.NaN, double.NaN),
            MovingRange: Series(SpcChartKind.MovingRange, "MR", 1, double.PositiveInfinity, 0),
            Xbar: null,
            Range: null,
            Ewma: Series(SpcChartKind.Ewma, "EWMA", 45, double.NaN, double.NaN),
            Cusum: Series(SpcChartKind.Cusum, "CUSUM", 45, double.NaN, double.NaN),
            Violations: Array.Empty<SpcViolation>());

        var group = new SpcGroupAnalysis(
            GroupKey: "G1",
            ModelName: "EXP-MODEL",
            Standard: "CN",
            SpecVersionKey: "v1",
            VersionLabel: "v1",
            SpecFrom: DateTime.Today.AddDays(-30),
            RecordCount: 12,
            NgCount: 0,
            Items: new[] { item },
            NgReasons: Array.Empty<SpcParetoRow>(),
            Shifts: SpcShiftComparison.Empty,
            Correlations: Array.Empty<SpcCorrelationRow>());

        return new SpcReport(
            From: DateTime.Today.AddDays(-3),
            To: DateTime.Today,
            LineNum: 1,
            StandardFilter: "CN",
            Scope: new SpcDataScope(12, 12, 0, 0, 0),
            Groups: new[] { group },
            TrendWarnings: Array.Empty<SpcTrendWarning>(),
            Options: SpcOptions.Default);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
