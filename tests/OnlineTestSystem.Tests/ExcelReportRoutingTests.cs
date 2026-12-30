using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// Excel 导出按标准分流：公制（CN/EU）走 IEC 模板，美标（US）走 ASTM 模板，混合标准在同一工作簿内分表输出。
/// </summary>
public class ExcelReportRoutingTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _reportDirectory;

    public ExcelReportRoutingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_xlsx_route_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _reportDirectory = FindReportDirectory();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ExportRecordsRouted_UsRecords_UsesAstmTemplateAndUnits()
    {
        var record = new TestRecord
        {
            RecId = "R-US",
            Sn = "SN-US",
            ModelName = "US-MODEL",
            LineNum = 1,
            Standard = "US",
            Unit = "CFM",
            TestOpenPower = 690,
            TestOpenCurrent = 3.4,
            TestQ = 78.5,
            ExportP = 210,
            ExportEta = "32.5",
            TestVacuum = 22.5,
            TestVacuum1 = 15.2,
            TestQ1 = 74.2,
            ExportAirWatts = 48.2,
            TestValue = "OK",
            AddTime = new DateTime(2026, 12, 30, 10, 20, 30),
            SpecSnapshotJson = Snap(TestStandard.US)
        };
        string output = Path.Combine(_tempDir, "us.xlsx");

        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");

        using var wb = new XLWorkbook(output);
        Assert.Equal(2, wb.Worksheets.Count);
        var summary = wb.Worksheet(1);
        Assert.Equal("ASTM F558", summary.Name);
        Assert.Equal("Air Flow(CFM)", summary.Cell(2, 7).GetString());
        Assert.Equal("Max Vacuum(inH2O)", summary.Cell(2, 10).GetString());
        Assert.Equal("Air Watts(AW)", summary.Cell(2, 11).GetString());
        Assert.Equal("Standard", summary.Cell(2, 12).GetString());

        Assert.Equal("R-US", summary.Cell(3, 1).GetString());
        Assert.Equal(78.5, summary.Cell(3, 7).GetDouble(), 3);
        Assert.Equal(210, summary.Cell(3, 8).GetDouble(), 3);
        Assert.Equal(32.5, summary.Cell(3, 9).GetDouble(), 3);
        Assert.Equal(22.5, summary.Cell(3, 10).GetDouble(), 3);
        Assert.Equal(48.2, summary.Cell(3, 11).GetDouble(), 3);
        Assert.Equal("US", summary.Cell(3, 12).GetString());

        var raw = wb.Worksheet(2);
        Assert.Equal("ASTM Raw Records", raw.Name);
        Assert.Equal(15.2, raw.Cell(3, 13).GetDouble(), 3);
        Assert.Equal(22.5, raw.Cell(3, 14).GetDouble(), 3);
        Assert.Equal(48.2, raw.Cell(3, 25).GetDouble(), 3);
        Assert.Equal("US", raw.Cell(3, 26).GetString());
    }

    [Fact]
    public void ExportRecordsRouted_MetricRecords_KeepIecTemplateLayout()
    {
        var record = new TestRecord
        {
            RecId = "R-CN",
            Sn = "SN-CN",
            ModelName = "CN-MODEL",
            LineNum = 2,
            Standard = "CN",
            Unit = "L/s",
            TestOpenPower = 690,
            TestOpenCurrent = 3.4,
            TestQ = 55.5,
            TestP2 = 210,
            TestEta = 30,
            TestVacuum = 5.6,
            TestValue = "OK",
            AddTime = new DateTime(2026, 12, 30, 9, 0, 0),
            SpecSnapshotJson = Snap(TestStandard.CN)
        };
        string output = Path.Combine(_tempDir, "cn.xlsx");

        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");

        using var wb = new XLWorkbook(output);
        Assert.Equal(2, wb.Worksheets.Count);
        var summary = wb.Worksheet(1);
        Assert.Equal("Blast Air Volume", summary.Cell(2, 7).GetString());
        Assert.Equal("Max Vacuum(kPa)", summary.Cell(2, 10).GetString());
        Assert.Equal("R-CN", summary.Cell(3, 1).GetString());
        Assert.Equal("55.5L/s", summary.Cell(3, 7).GetString());
        Assert.Equal(5.6, summary.Cell(3, 10).GetDouble(), 3);
        Assert.DoesNotContain(wb.Worksheets, w => w.Name == "ASTM F558");
    }

    [Fact]
    public void ExportRecordsRouted_MixedStandards_SplitsIntoAstmSheetsInSameWorkbook()
    {
        var cn = new TestRecord
        {
            RecId = "R-MIX-CN",
            Sn = "SN-1",
            ModelName = "CN-M",
            LineNum = 1,
            Standard = "CN",
            Unit = "L/s",
            TestQ = 55.5,
            TestVacuum = 5.6,
            TestValue = "OK",
            AddTime = new DateTime(2026, 12, 30, 8, 0, 0),
            SpecSnapshotJson = Snap(TestStandard.CN)
        };
        var us = new TestRecord
        {
            RecId = "R-MIX-US",
            Sn = "SN-2",
            ModelName = "US-M",
            LineNum = 1,
            Standard = "US",
            Unit = "CFM",
            TestQ = 78.5,
            TestVacuum = 22.5,
            ExportAirWatts = 48.2,
            TestValue = "OK",
            AddTime = new DateTime(2026, 12, 30, 8, 5, 0),
            SpecSnapshotJson = Snap(TestStandard.US)
        };
        string output = Path.Combine(_tempDir, "mixed.xlsx");

        new ExcelReportExporter().ExportRecordsRouted(
            new[] { cn, us }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");

        using var wb = new XLWorkbook(output);
        Assert.Equal(4, wb.Worksheets.Count);

        // IEC 汇总页只写公制记录
        var iecSummary = wb.Worksheet(1);
        Assert.Equal("R-MIX-CN", iecSummary.Cell(3, 1).GetString());
        Assert.True(string.IsNullOrEmpty(iecSummary.Cell(4, 1).GetString()));

        // ASTM 汇总页只写美标记录，单位列头为 CFM / inH2O / AW
        var astmSummary = wb.Worksheets.First(w => w.Name == "ASTM F558");
        Assert.Equal("Air Flow(CFM)", astmSummary.Cell(2, 7).GetString());
        Assert.Equal("R-MIX-US", astmSummary.Cell(3, 1).GetString());
        Assert.Equal(78.5, astmSummary.Cell(3, 7).GetDouble(), 3);
        Assert.Equal(22.5, astmSummary.Cell(3, 10).GetDouble(), 3);
        Assert.Equal(48.2, astmSummary.Cell(3, 11).GetDouble(), 3);
        Assert.True(string.IsNullOrEmpty(astmSummary.Cell(4, 1).GetString()));

        // ASTM 原始记录页也只写美标记录
        var astmRaw = wb.Worksheets.First(w => w.Name == "ASTM Raw Records");
        Assert.Equal("R-MIX-US", astmRaw.Cell(3, 1).GetString());
        Assert.True(string.IsNullOrEmpty(astmRaw.Cell(4, 1).GetString()));
    }

    private static string Snap(TestStandard standard) => SpecSnapshot.From(
        new VacuumModelSetting
        {
            Standard = standard,
            FlowUnit = standard == TestStandard.US ? FlowUnit.Cfm : FlowUnit.LiterPerSecond,
            RotateVol = standard == TestStandard.US ? 120 : 220,
            RatedFrequencyHz = standard == TestStandard.US ? 60 : 50
        },
        new CalibrationProfile()).ToJson();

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
}
