using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 专业报告：模板目录、步骤判定分组、原因码、报告编号与 PDF 生成。
/// </summary>
public sealed class ProfessionalReportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots-pro-report-{Guid.NewGuid():N}");

    public ProfessionalReportTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void TemplateCatalog_HasSevenTemplates()
    {
        Assert.Equal(7, ReportTemplateCatalog.All.Count);
        Assert.Equal(7, ReportTemplateCatalog.All.Select(x => x.Kind).Distinct().Count());
        Assert.All(ReportTemplateCatalog.All, x => Assert.False(string.IsNullOrWhiteSpace(x.Code)));
        Assert.Equal(7, Enum.GetValues<ReportTemplateKind>().Length);
    }

    [Fact]
    public void StepResults_GroupByStepAndMapReasonCode()
    {
        var record = BuildRecord(openPower: 950, result: "NG");
        var builder = new TestReportDataBuilder();
        var service = new ProfessionalReportService(new TestDbFactory(Options()));

        var steps = service.BuildStepResults(record, SpecSnapshot.TryParse(record.SpecSnapshotJson), ReportTexts.Default);

        Assert.Equal(2, steps.Count);
        var open = Assert.Single(steps.Where(x => x.Step == TestSteps.Open));
        var power = Assert.Single(open.Items.Where(x => x.Key == JudgeItemKeys.Power));
        Assert.Equal(ReportItemStatus.Fail, power.Status);
        Assert.Equal(ReportReasonCodes.OutOfUpperLimit, power.ReasonCode);
        Assert.Equal(ReportItemStatus.Fail, open.Status);

        var vac = Assert.Single(steps.Where(x => x.Step == TestSteps.Vac));
        Assert.Equal(ReportItemStatus.Pass, vac.Status);
        Assert.NotNull(builder.Build(record, ReportTexts.Default));
    }

    [Fact]
    public async Task BuildAsync_SingleUnit_ContainsCompanyStepsAndSamples()
    {
        await using var db = await CreateDbAsync();
        db.ReportStationProfiles.Add(new ReportStationProfile
        {
            CompanyName = "示例精密制造有限公司",
            DeviceCode = "OTS-3F-001",
            StationCode = "WS-01",
            ReportNoPrefix = "RPT",
            StandardVersion = "GB/T 20291.1-2014"
        });
        db.CalibrationProfiles.Add(new CalibrationProfile
        {
            ProfileKey = "Amend3a",
            CertificateNo = "CAL-2026-001",
            CalibratedAt = new DateTime(2026, 1, 1),
            ValidUntil = new DateTime(2027, 1, 1),
            Laboratory = "计量中心"
        });
        var record = BuildRecord(openPower: 600, result: "OK");
        db.TestRecords.Add(record);
        await db.SaveChangesAsync();

        var service = new ProfessionalReportService(new TestDbFactory(Options()));
        var data = await service.BuildAsync(
            new ReportRequest(
                ReportTemplateKind.SingleUnitInspection,
                new DateTime(2026, 12, 30),
                new DateTime(2026, 12, 30),
                RecordId: record.RecId),
            ReportTexts.Default,
            "tester");

        Assert.Equal("示例精密制造有限公司", data.Station.CompanyName);
        Assert.Equal("OTS-3F-001", data.Station.DeviceCode);
        Assert.Equal("WS-01", data.Station.StationCode);
        Assert.Equal("CAL-2026-001", data.Calibration.CertificateNo);
        Assert.StartsWith("RPT-", data.ReportNo);
        Assert.Equal(2, data.StepResults.Count);
        Assert.Equal(2, data.SamplePoints.Count);
        Assert.Single(data.Products);
        Assert.Equal("OK", data.OverallResult);
        Assert.Equal(ReportTemplateCatalog.CurrentVersion, data.TemplateVersion);
    }

    [Fact]
    public async Task BuildAsync_AllSevenTemplates_ProduceExpectedSections()
    {
        await using var db = await CreateDbAsync();
        db.ReportStationProfiles.Add(new ReportStationProfile
        {
            CompanyName = "Example Manufacturing",
            ReportNoPrefix = "RPT",
            TemplateVersion = "1.0"
        });
        db.CalibrationProfiles.Add(new CalibrationProfile
        {
            ProfileKey = "Amend3a",
            CertificateNo = "CAL-001",
            ValidUntil = new DateTime(2027, 1, 1)
        });
        db.TestRecords.Add(BuildRecord(openPower: 600, result: "OK"));
        await db.SaveChangesAsync();

        var service = new ProfessionalReportService(new TestDbFactory(Options()));
        var from = new DateTime(2026, 12, 30);
        var to = new DateTime(2026, 12, 30);

        foreach (var kind in Enum.GetValues<ReportTemplateKind>())
        {
            var data = await service.BuildAsync(
                new ReportRequest(
                    kind, from, to,
                    Sn: "SN-0001",
                    ModelName: "C3003-B3",
                    AcceptanceRows: kind is ReportTemplateKind.FAT or ReportTemplateKind.SAT
                        ? ProfessionalReportService.DefaultAcceptanceRows(kind)
                        : null),
                ReportTexts.Default,
                "tester");

            Assert.Equal(kind, data.TemplateKind);
            Assert.Equal("Example Manufacturing", data.Station.CompanyName);
            Assert.NotEmpty(data.StepResults);

            if (kind is ReportTemplateKind.BatchDelivery or ReportTemplateKind.FAT or ReportTemplateKind.SAT)
                Assert.NotNull(data.BatchSummary);
            if (kind == ReportTemplateKind.EquipmentRepeatability)
                Assert.NotNull(data.Statistics);
            if (kind is ReportTemplateKind.FAT or ReportTemplateKind.SAT)
                Assert.NotEmpty(data.AcceptanceRows!);
            if (kind == ReportTemplateKind.Calibration)
                Assert.Equal("Amend3a", data.Calibration.ProfileKey);
        }
    }

    [Fact]
    public async Task NextReportNo_FollowsDailySequence()
    {
        await using var db = await CreateDbAsync();
        db.ReportIssuances.Add(new ReportIssuance
        {
            ReportNo = "RPT-20261230-0001",
            TemplateKind = ReportTemplateKind.SingleUnitInspection,
            TemplateVersion = "1.0"
        });
        await db.SaveChangesAsync();

        var service = new ProfessionalReportService(new TestDbFactory(Options()));
        string next = await service.NextReportNoAsync("RPT", new DateTime(2026, 12, 30));
        Assert.Equal("RPT-20261230-0002", next);
    }

    [Fact]
    public async Task ProfessionalPdf_GeneratesFile()
    {
        await using var db = await CreateDbAsync();
        db.ReportStationProfiles.Add(new ReportStationProfile
        {
            CompanyName = "Example Manufacturing",
            DeviceCode = "DEV-01",
            StationCode = "ST-01"
        });
        var record = BuildRecord(openPower: 600, result: "OK");
        db.TestRecords.Add(record);
        await db.SaveChangesAsync();

        var service = new ProfessionalReportService(new TestDbFactory(Options()));
        var data = await service.BuildAsync(
            new ReportRequest(
                ReportTemplateKind.SingleUnitInspection,
                new DateTime(2026, 12, 30),
                new DateTime(2026, 12, 30),
                RecordId: record.RecId),
            ReportTexts.Default,
            "tester");

        string path = Path.Combine(_tempDir, "report.pdf");
        new ProfessionalPdfReportGenerator().Generate(data, ReportTexts.Default, ProfessionalLabels(), path);

        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 3000, $"PDF too small: {bytes.Length}");
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }

    private static TestRecord BuildRecord(double openPower, string result)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "C3003-B3",
            QLo = 0,
            QHi = 100,
            OpenPowerLo = 0,
            OpenPowerHi = 800,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 900,
            EfficLo = 10,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50,
            EnableOpenTest = true,
            EnableVacTest = true
        };
        var snapshot = SpecSnapshot.From(model, new CalibrationProfile { ProfileKey = "Amend3a" });

        var samples = new[]
        {
            new ReportSamplePoint(TestSteps.Open, 1, 1000, 220.1, 2.5, 550, 50, 1.2, null),
            new ReportSamplePoint(TestSteps.Open, 2, 1200, 220.2, 2.6, 560, 50, 1.3, null)
        };

        return new TestRecord
        {
            RecId = "20261230120000",
            Sn = "SN-0001",
            ModelName = "C3003-B3",
            LineNum = 1,
            AddTime = new DateTime(2026, 12, 30, 12, 0, 0),
            Unit = "L/s",
            TestQ = 55.5,
            TestOpenPower = openPower,
            TestOpenCurrent = 2.5,
            TestVacuum = 12,
            TestValue = result,
            EnvTempC = 21.5,
            EnvHumiRh = 48,
            EnvPressureKpa = 101.2,
            OperatorDisplayName = "张三",
            SpecSnapshotJson = snapshot.ToJson(),
            SamplePointsJson = JsonSerializer.Serialize(samples)
        };
    }

    private static ProfessionalReportLabels ProfessionalLabels() => new();

    private DbContextOptions<AppDbContext> Options()
        => new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "report.db")}")
            .Options;

    private async Task<AppDbContext> CreateDbAsync()
    {
        var db = new AppDbContext(Options());
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 清理失败不影响测试结果。
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}