using System.Runtime.CompilerServices;
using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 报告数值状态：真实 0 与未测试/无效/跳过/仪器异常必须区分，PDF 与 Excel 使用同一份数据模型。
/// </summary>
public class ReportMeasurementTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _reportDirectory;

    public ReportMeasurementTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_meas_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _reportDirectory = FindReportDirectory();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static VacuumModelSetting Model(bool enableVac = true, bool enableEta = true, double qHi = 100)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "MEAS-M",
            Standard = TestStandard.CN,
            FlowUnit = FlowUnit.LiterPerSecond,
            RotateVol = 220,
            EnableOpenTest = true,
            EnableEta1Test = enableEta,
            EnableVacTest = enableVac,
            QLo = 0,
            QHi = qHi,
            OpenPowerLo = 0,
            OpenPowerHi = 900,
            OpenCurLo = 0,
            OpenCurHi = 10,
            P2Lo = 0,
            P2Hi = 500,
            EfficLo = 0,
            EfficHi = 90,
            VacuumLo = 0,
            VacuumHi = 50
        };
        model.EnsureStepLimits();
        return model;
    }

    private static string Snapshot(
        bool enableVac = true, bool enableEta = true,
        string? executedSteps = null, string? measuredItems = null, string? verdict = null)
    {
        var snapshot = SpecSnapshot.From(Model(enableVac, enableEta), new CalibrationProfile { ProfileKey = "Amend3a" });
        snapshot.ExecutedSteps = executedSteps ?? string.Empty;
        snapshot.MeasuredItems = measuredItems ?? string.Empty;
        snapshot.TestVerdict = verdict ?? string.Empty;
        return snapshot.ToJson();
    }

    private static TestRecord Record(string snapshotJson) => new()
    {
        RecId = "MEAS-001",
        Sn = "SN-MEAS",
        ModelName = "MEAS-M",
        LineNum = 1,
        Unit = "L/s",
        TestOpenPower = 690,
        TestOpenCurrent = 3.45,
        TestQ = 55.5,
        TestP2 = 210,
        TestEta = 30,
        ExportP = 210,
        ExportEfficiencyPct = 30,
        ExportEta = "30",
        TestVacuum = 10,
        TestOpenVac = 0,
        TestOpenP2 = 0,
        TestOpenEta = 0,
        TestVacPower = 0,
        TestVacCurrent = 0,
        TestVacQ = 0,
        TestVacP2 = 0,
        TestVacEta = 0,
        TestValue = "OK",
        AddTime = new DateTime(2026, 12, 30, 9, 0, 0),
        SpecSnapshotJson = snapshotJson
    };

    [Fact]
    public void RealZero_IsMeasuredAndDisplayedAsZeroInPdfAndExcel()
    {
        var record = Record(Snapshot());
        var builder = new TestReportDataBuilder();

        var measurements = builder.BuildMeasurements(record);
        Assert.Equal(MeasurementStatus.Measured, measurements["VacQ"].Status);
        Assert.Equal(0, measurements["VacQ"].Value);
        Assert.Equal(MeasurementStatus.Measured, measurements["OpenVacuum"].Status);
        Assert.Equal(0, measurements["OpenVacuum"].Value);

        var report = builder.Build(record, ReportTexts.Default);
        var vacQRow = Assert.Single(report.Rows, x => x.Key == "VacQ");
        Assert.Equal("0", vacQRow.Value);
        Assert.Equal(MeasurementStatus.Measured, vacQRow.Measurement!.Status);
        Assert.Equal("0", Assert.Single(report.Rows, x => x.Key == "OpenVacuum").Value);

        string output = Path.Combine(_tempDir, "real-zero.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");

        using var wb = new XLWorkbook(output);
        var raw = wb.Worksheet(2);
        Assert.Equal(0, raw.Cell(3, 17).GetDouble(), 6); // OpenVacuum
        Assert.Equal(0, raw.Cell(3, 22).GetDouble(), 6); // VacQ 真实 0
        Assert.Equal(0, raw.Cell(3, 20).GetDouble(), 6); // VacPower
    }

    [Fact]
    public void UntestedStep_IsBlankInExcelAndOmittedFromPdfRows()
    {
        var record = Record(Snapshot(enableVac: false));
        // 未测试步骤在记录中不产生有效读数（默认 0 不应被当成实测 0）
        record.TestVacuum = 0;
        record.TestVacPower = 0;
        record.TestVacCurrent = 0;
        record.TestVacQ = 0;
        record.TestVacP2 = 0;
        record.TestVacEta = 0;
        var builder = new TestReportDataBuilder();

        var measurements = builder.BuildMeasurements(record);
        Assert.Equal(MeasurementStatus.Untested, measurements["Vacuum"].Status);
        Assert.Equal(MeasurementStatus.Untested, measurements["VacQ"].Status);

        var report = builder.Build(record, ReportTexts.Default);
        Assert.DoesNotContain(report.Rows, x => x.Key == "Vacuum");
        Assert.DoesNotContain(report.Rows, x => x.Key == "VacQ");

        string output = Path.Combine(_tempDir, "untested.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");

        using var wb = new XLWorkbook(output);
        var raw = wb.Worksheet(2);
        Assert.True(string.IsNullOrEmpty(raw.Cell(3, 14).GetString()));
        Assert.True(string.IsNullOrEmpty(raw.Cell(3, 22).GetString()));
    }

    [Fact]
    public void SkippedStep_IsMarkedSkippedAndBlankInExcel()
    {
        // 快照启用了 Open + Vac，但实际只执行了 Open
        var record = Record(Snapshot(executedSteps: "Open", measuredItems: "Q,OpenPower,OpenCurrent"));
        var builder = new TestReportDataBuilder();

        var measurements = builder.BuildMeasurements(record);
        Assert.Equal(MeasurementStatus.Skipped, measurements["Vacuum"].Status);
        Assert.Equal(MeasurementStatus.Measured, measurements["Q"].Status);

        var report = builder.Build(record, ReportTexts.Default);
        var vacuum = Assert.Single(report.Rows, x => x.Key == "Vacuum");
        Assert.Equal("—", vacuum.Value);
        Assert.Equal(MeasurementStatus.Skipped, vacuum.Measurement!.Status);

        string output = Path.Combine(_tempDir, "skipped.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");
        using var wb = new XLWorkbook(output);
        Assert.True(string.IsNullOrEmpty(wb.Worksheet(2).Cell(3, 14).GetString()));
    }

    [Fact]
    public void InvalidEfficiency_IsMarkedInvalidInPdfAndBlankInExcel()
    {
        var usSnapshot = SpecSnapshot.From(new VacuumModelSetting
        {
            ModelName = "MEAS-M",
            Standard = TestStandard.US,
            FlowUnit = FlowUnit.Cfm,
            RotateVol = 120,
            RatedFrequencyHz = 60,
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = true
        }, new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
        var record = Record(usSnapshot);
        record.Standard = "US";
        record.ExportEfficiencyPct = null;
        record.ExportEta = "1,234"; // 历史歧义字符串
        var builder = new TestReportDataBuilder();

        var measurements = builder.BuildMeasurements(record);
        Assert.Equal(MeasurementStatus.Invalid, measurements["Eta"].Status);
        Assert.Equal("InvalidEfficiency", measurements["Eta"].ErrorCode);

        var report = builder.Build(record, ReportTexts.Default);
        var etaRow = Assert.Single(report.Rows, x => x.Key == "Eta");
        Assert.Equal("—", etaRow.Value);
        Assert.Equal(MeasurementStatus.Invalid, etaRow.Measurement!.Status);
        Assert.Equal(JudgementStatus.NotTested, etaRow.Status);

        string output = Path.Combine(_tempDir, "invalid.xlsx");
        new ExcelReportExporter().ExportRecordsRouted(
            new[] { record }, _reportDirectory, output, "Raw Records", "ASTM Raw Records");
        using var wb = new XLWorkbook(output);
        Assert.True(string.IsNullOrEmpty(wb.Worksheet(1).Cell(3, 9).GetString()));
        Assert.True(string.IsNullOrEmpty(wb.Worksheet(2).Cell(3, 9).GetString()));
    }

    [Fact]
    public void EquipmentError_NonFiniteValue_IsMarkedError()
    {
        var record = Record(Snapshot(verdict: nameof(TestVerdict.EquipmentError)));
        record.TestQ = double.NaN;

        var measurements = new TestReportDataBuilder().BuildMeasurements(record);

        Assert.Equal(MeasurementStatus.Error, measurements["Q"].Status);
        Assert.Null(measurements["Q"].Value);
    }

    [Fact]
    public void HistoryReExport_UsesFrozenSnapshot_NotCurrentModelChanges()
    {
        var record = Record(Snapshot());
        var first = new TestReportDataBuilder().Build(record, ReportTexts.Default);
        string firstJson = record.SpecSnapshotJson;

        // 模拟之后配方被修改（限值/步骤变化），历史记录重新导出仍读取记录内冻结快照
        var changedModel = Model();
        changedModel.QHi = 1;
        changedModel.EnableVacTest = false;
        Assert.NotEqual(changedModel.QHi, SpecSnapshot.TryParse(firstJson)!.QHi);

        var second = new TestReportDataBuilder().Build(record, ReportTexts.Default);

        Assert.Equal(firstJson, record.SpecSnapshotJson);
        Assert.Equal(first.Rows.Count, second.Rows.Count);
        Assert.Equal(first.Rows.Single(x => x.Key == "Q").Hi, second.Rows.Single(x => x.Key == "Q").Hi);
        Assert.Equal(first.Rows.Single(x => x.Key == "VacQ").Value, second.Rows.Single(x => x.Key == "VacQ").Value);
    }

    private static string FindReportDirectory([CallerFilePath] string sourceFile = "")
    {
        foreach (string start in new[]
                 {
                     Path.GetDirectoryName(sourceFile) ?? string.Empty,
                     AppContext.BaseDirectory,
                     Directory.GetCurrentDirectory()
                 })
        {
            if (string.IsNullOrEmpty(start)) continue;
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "src", "OnlineTestSystem.Wpf", "Report");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("Report template directory not found.");
    }
}
