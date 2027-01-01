using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using Xunit;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 报告测量项构建：全开/全闭的派生量也要出现在报告里，
/// 但值为 0 时（当时未启用该项判定）必须跳过，避免凭空出行伪造 NG。
/// </summary>
public class TestReportDataBuilderTests
{
    private static VacuumModelSetting Model()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "REPORT-M",
            EnableOpenTest = true,
            EnableVacTest = true
        };
        model.EnsureStepLimits();
        return model;
    }

    private static string SnapshotJson()
        => SpecSnapshot.From(Model(), new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3)).ToJson();

    [Fact]
    public void Build_CarriesReportParametersFromRecord()
    {
        var record = new TestRecord
        {
            RecId = "R-PARAM",
            ModelName = "REPORT-M",
            MotorModel = "MM-220",
            ProductName = "Vacuum Cleaner",
            ProductModel = "VC-100",
            SpecSnapshotJson = SnapshotJson()
        };

        var data = new TestReportDataBuilder().Build(record, ReportTexts.Default);

        Assert.Equal("MM-220", data.MotorModel);
        Assert.Equal("Vacuum Cleaner", data.ProductName);
        Assert.Equal("VC-100", data.ProductModel);
        Assert.True(data.HasReportParameters);
    }

    [Fact]
    public void BuildMeasuredItems_IncludesDerivedOpenAndClosedValues()
    {
        var record = new TestRecord
        {
            RecId = "R1",
            ModelName = "REPORT-M",
            TestQ = 25,
            TestOpenPower = 690,
            TestOpenCurrent = 3.4,
            TestOpenVac = 0.62,
            TestOpenP2 = 210,
            TestOpenEta = 30,
            TestVacuum = 5.6,
            TestVacPower = 495,
            TestVacCurrent = 2.45,
            TestValue = "OK",
            SpecSnapshotJson = SnapshotJson()
        };

        var keys = new TestReportDataBuilder()
            .BuildMeasuredItems(record)
            .Select(x => x.Key)
            .ToList();

        Assert.Contains("OpenVacuum", keys);
        Assert.Contains("OpenP2", keys);
        Assert.Contains("OpenEta", keys);
        Assert.Contains("VacPower", keys);
        Assert.Contains("VacCurrent", keys);
        // 全闭风量恒为 0，但这是真实测量值，必须保留为 0 行而不是当作未测试丢弃
        Assert.Contains("VacQ", keys);
    }

    [Fact]
    public void BuildMeasuredItems_IncludesZeroMeasurementsOfEnabledSteps()
    {
        // 启用步骤的派生量为 0 属于真实测量值，不能因 0 被当成未测试而丢弃
        var record = new TestRecord
        {
            RecId = "R2",
            ModelName = "REPORT-M",
            TestQ = 25,
            TestOpenPower = 690,
            TestOpenCurrent = 3.4,
            TestVacuum = 5.6,
            TestValue = "OK",
            SpecSnapshotJson = SnapshotJson()
        };

        var items = new TestReportDataBuilder().BuildMeasuredItems(record);

        Assert.Equal(
            new[]
            {
                "Q", "OpenPower", "OpenCurrent", "OpenVacuum", "OpenP2", "OpenEta",
                "Vacuum", "VacPower", "VacCurrent", "VacQ", "VacP2", "VacEta"
            },
            items.Select(x => x.Key));
        Assert.All(items.Where(x => x.Key is "OpenVacuum" or "OpenP2" or "OpenEta"
                or "VacPower" or "VacCurrent" or "VacQ" or "VacP2" or "VacEta"),
            x =>
            {
                Assert.Equal(0, x.Value);
                Assert.Equal(MeasurementStatus.Measured, x.MeasurementStatus);
            });
    }
}
