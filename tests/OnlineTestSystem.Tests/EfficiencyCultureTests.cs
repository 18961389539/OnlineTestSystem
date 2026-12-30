using System.Globalization;
using System.Reflection;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

[CollectionDefinition("CultureSensitive", DisableParallelization = true)]
public sealed class CultureSensitiveCollection { }

/// <summary>
/// 效率数值化与区域无关性验收：zh-CN / en-US / de-DE / fr-FR 下
/// 测量结果、OK/NG 判定、数据库存储、PDF/Excel 数值与申报值判定保持一致。
/// </summary>
[Collection("CultureSensitive")]
public class EfficiencyCultureTests : IDisposable
{
    private readonly CultureInfo _originalCulture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _originalUiCulture = CultureInfo.CurrentUICulture;
    private readonly string _tempDir;

    public EfficiencyCultureTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_eta_culture_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _originalCulture;
        CultureInfo.CurrentUICulture = _originalUiCulture;
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static void SetCulture(string name)
    {
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void SameRecord_FourCultures_ProduceIdenticalDbReportPdfExcelAndDeclaredJudgement(string culture)
    {
        SetCulture(culture);
        var record = SampleRecord(25.36);
        var texts = DefaultTexts();

        // 1) 申报值判定：使用数值列，不经过字符串解析
        double? measuredEta = EfficiencyValue.Of(record);
        Assert.Equal(25.36, measuredEta);
        var declared = DeclaredValueVerifier.Verify(
            700, 180, 25, 10, record.TestOpenPower, record.ExportP, measuredEta ?? double.NaN);
        Assert.NotEmpty(declared);
        Assert.All(declared, row => Assert.True(row.Passed));

        // 2) 数据库存储：数值列与兼容字符串列都区域无关
        Assert.Equal(25.36, record.ExportEfficiencyPct);
        Assert.Equal("25.36", record.ExportEta);

        // 3) PDF 数据源（TestReportData.Rows / DeclaredRows）
        var data = new TestReportDataBuilder().Build(record, texts);
        var etaRow = Assert.Single(data.Rows, r => r.Key == "Eta");
        Assert.Equal("25.36", etaRow.Value);
        Assert.Equal(JudgementStatus.Ok, etaRow.Status);
        var declaredEta = Assert.Single(data.DeclaredRows!, r => r.Key == DeclaredValueVerifier.EfficiencyKey);
        Assert.Equal("25.36", declaredEta.Measured);
        Assert.True(declaredEta.Passed);

        string pdf = Path.Combine(_tempDir, $"report_{culture}.pdf");
        new PdfReportGenerator().Generate(data, texts, pdf);
        Assert.True(File.Exists(pdf) && new FileInfo(pdf).Length > 0);

        // 4) Excel 数值单元格：IEC 模板第 9 列取 TestEta，ASTM 模板第 9 列取 ExportEfficiencyPct
        string xlsx = Path.Combine(_tempDir, $"export_{culture}.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, FindReportDirectory(), xlsx, "Raw Records", "ASTM Raw Records");
        using (var wb = new XLWorkbook(xlsx))
        {
            Assert.Equal(25.36, wb.Worksheet(1).Cell(3, 9).GetDouble(), 3);
            Assert.Equal(25.36, wb.Worksheet(2).Cell(3, 9).GetDouble(), 3);
        }

        var usRecord = SampleRecord(25.36);
        usRecord.RecId = "20261230170001";
        usRecord.Standard = "US";
        usRecord.SpecSnapshotJson = UsSnapshot();
        string astmXlsx = Path.Combine(_tempDir, $"astm_{culture}.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { usRecord }, FindReportDirectory(), astmXlsx, "Raw Records", "ASTM Raw Records");
        using (var wb = new XLWorkbook(astmXlsx))
        {
            Assert.Equal(25.36, wb.Worksheet(1).Cell(3, 9).GetDouble(), 3);
            Assert.Equal(25.36, wb.Worksheet(2).Cell(3, 9).GetDouble(), 3);
        }
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public async Task TestEngine_FourCultures_WritesCultureIndependentEfficiency(string culture)
    {
        SetCulture(culture);
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "CULTURE-GUARD",
            QTime = 1,
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = false,
            RotateVol = 220,
            EfficLo = 0,
            EfficHi = 90
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        var logs = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.LogMessage += msg => logs.Enqueue(msg);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.4, 680, 50),
            new EnvironmentReading(21, 50, 101.3,
                RawTemperature: 21, RawHumidity: 50, RawPressureKpa: 101.3),
            CancellationToken.None);

        Assert.True(record != null, "Sequence aborted: " + string.Join(" | ", logs));
        Assert.True(record!.TestValue == "OK",
            $"culture={culture}, reason={record.ReasonCode}, "
            + $"eta={record.ExportEfficiencyPct?.ToString(CultureInfo.InvariantCulture)}, "
            + $"P={record.ExportP.ToString(CultureInfo.InvariantCulture)}, "
            + $"Q={record.TestQ.ToString(CultureInfo.InvariantCulture)}");
        Assert.True(record.ExportEfficiencyPct.HasValue);
        Assert.Equal(EfficiencyValue.ToInvariantText(record.ExportEfficiencyPct.Value), record.ExportEta);
        Assert.DoesNotContain(",", record.ExportEta);
        Assert.InRange(record.ExportEfficiencyPct.Value, 0, 100);
        Assert.NotEqual(0, record.ExportEfficiencyPct.Value);
    }

    [Theory]
    [InlineData("25.36", 25.36, EfficiencyTextKind.InvariantDecimal)]
    [InlineData("25,36", 25.36, EfficiencyTextKind.CommaDecimal)]
    [InlineData("1,234", null, EfficiencyTextKind.Ambiguous)]
    [InlineData("1.234,56", null, EfficiencyTextKind.Ambiguous)]
    [InlineData("2536", null, EfficiencyTextKind.Ambiguous)]
    [InlineData("abc", null, EfficiencyTextKind.Ambiguous)]
    [InlineData("", null, EfficiencyTextKind.Empty)]
    public void EfficiencyValue_StrictParsing_RejectsAmbiguousAndNeverFallsBackToZero(
        string text, double? expected, EfficiencyTextKind expectedKind)
    {
        double? parsed = EfficiencyValue.TryParseWithKind(text, out var kind);
        Assert.Equal(expectedKind, kind);
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public void InvalidHistoricalEfficiency_ReportAndExcel_ShowInvalidStateNotZero()
    {
        var record = SampleRecord(25.36);
        record.ExportEfficiencyPct = null;
        record.ExportEta = "1,234"; // 历史 NumberStyles.Any 歧义数据

        Assert.Null(EfficiencyValue.Of(record));
        var items = new TestReportDataBuilder().BuildMeasuredItems(record);
        var eta = Assert.Single(items, i => i.Key == "Eta");
        Assert.False(eta.IsValidData);
        Assert.False(double.IsFinite(eta.Value));

        var data = new TestReportDataBuilder().Build(record, DefaultTexts());
        Assert.Equal("—", Assert.Single(data.Rows, r => r.Key == "Eta").Value);
        var declaredEta = Assert.Single(data.DeclaredRows!, r => r.Key == DeclaredValueVerifier.EfficiencyKey);
        Assert.Equal("—", declaredEta.Measured);
        Assert.False(declaredEta.Passed);

        // ASTM 路径以数值效率列为准：无效数据留空，绝不静默写成 0
        var usRecord = SampleRecord(25.36);
        usRecord.Standard = "US";
        usRecord.SpecSnapshotJson = UsSnapshot();
        usRecord.ExportEfficiencyPct = null;
        usRecord.ExportEta = "1,234";
        string xlsx = Path.Combine(_tempDir, "invalid.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { usRecord }, FindReportDirectory(), xlsx, "Raw Records", "ASTM Raw Records");
        using var wb = new XLWorkbook(xlsx);
        Assert.True(string.IsNullOrEmpty(wb.Worksheet(1).Cell(3, 9).GetString()));
        Assert.True(string.IsNullOrEmpty(wb.Worksheet(2).Cell(3, 9).GetString()));
    }

    [Fact]
    public async Task MigrationAuditor_BackfillsUnambiguousAndListsAmbiguousSeparately()
    {
        string dbPath = Path.Combine(_tempDir, "audit.db");
        IDbContextFactory<AppDbContext> factory = new SqliteContextFactory(dbPath);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            db.TestRecords.AddRange(
                Legacy("A-INV", "25.36"),
                Legacy("A-COMMA", "25,36"),
                Legacy("A-AMBIG", "1,234"),
                Legacy("A-EMPTY", ""));
            await db.SaveChangesAsync();
        }

        var auditor = new EfficiencyMigrationAuditor(factory);
        var result = await auditor.AuditAndBackfillAsync();

        Assert.Equal(1, result.BackfilledInvariant);
        Assert.Equal(1, result.BackfilledCommaDecimal);
        Assert.Equal(1, result.AmbiguousCount);
        Assert.Equal(1, result.EmptyCount);
        Assert.Equal("A-AMBIG", Assert.Single(result.AmbiguousEntries).RecId);
        Assert.Contains("1,234", result.BuildAmbiguousReportCsv());

        await using (var db = await factory.CreateDbContextAsync())
        {
            var rows = await db.TestRecords.OrderBy(r => r.RecId).ToListAsync();
            Assert.Equal(25.36, rows.Single(r => r.RecId == "A-INV").ExportEfficiencyPct);
            Assert.Equal(25.36, rows.Single(r => r.RecId == "A-COMMA").ExportEfficiencyPct);
            Assert.Null(rows.Single(r => r.RecId == "A-AMBIG").ExportEfficiencyPct);
            Assert.Null(rows.Single(r => r.RecId == "A-EMPTY").ExportEfficiencyPct);
        }
    }

    private static TestRecord Legacy(string recId, string eta) => new()
    {
        RecId = recId,
        Sn = recId,
        ModelName = "LEGACY",
        ExportEta = eta,
        ExportEfficiencyPct = null,
        TestValue = "OK",
        SpecSnapshotJson = string.Empty
    };

    private static TestRecord SampleRecord(double etaPct)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "CULTURE-GUARD",
            Standard = TestStandard.EU,
            EnableOpenTest = true,
            EnableEta1Test = true,
            DeclaredInputPowerW = 700,
            DeclaredSuctionPowerW = 180,
            DeclaredEfficiencyPct = 25,
            DeclaredVerificationTolerancePct = 10,
            DeclaredValuesParticipateInJudgement = true
        };
        var spec = SpecSnapshot.From(model, new CalibrationProfile(), "Sensor");
        return new TestRecord
        {
            RecId = "20261230170000",
            Sn = "SN-EU-0001",
            ModelName = model.ModelName,
            Standard = "EU",
            Unit = "L/s",
            TestOpenPower = 600,
            ExportP = 210,
            TestEta = etaPct,
            ExportEfficiencyPct = etaPct,
            ExportEta = EfficiencyValue.ToInvariantText(etaPct),
            TestVacuum = 12,
            TestValue = "OK",
            AddTime = new DateTime(2026, 12, 30, 17, 0, 0),
            EnvTempC = 21.5,
            EnvHumiRh = 48,
            EnvPressureKpa = 101.2,
            SpecSnapshotJson = spec.ToJson()
        };
    }

    private static string UsSnapshot() => SpecSnapshot.From(
        new VacuumModelSetting
        {
            Standard = TestStandard.US,
            FlowUnit = FlowUnit.Cfm,
            RotateVol = 120,
            RatedFrequencyHz = 60,
            EnableOpenTest = true,
            EnableEta1Test = true
        },
        new CalibrationProfile()).ToJson();

    private static ReportTexts DefaultTexts()
    {
        // 报告文案与数值无关；用参数名填充必需文案，专注验证数值格式一致性。
        var ctor = typeof(ReportTexts).GetConstructors().Single();
        var args = ctor.GetParameters()
            .Select(p => p.HasDefaultValue ? p.DefaultValue! : p.Name!)
            .ToArray();
        return (ReportTexts)ctor.Invoke(args);
    }

    private static string FindReportDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "OnlineTestSystem.Wpf", "Report");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Report template directory not found.");
    }

    private sealed class SqliteContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly string _path;
        public SqliteContextFactory(string path) => _path = path;
        public AppDbContext CreateDbContext()
            => new(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={_path}").Options);
    }
}
