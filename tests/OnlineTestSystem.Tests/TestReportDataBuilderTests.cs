using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using Xunit;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 报告测量项构建：v3.3 起全开/全闭的派生量也要出现在报告里，
/// 但值为 0 时必须跳过 —— 老记录没有这几列，凭空出行会伪造 NG。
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
            TestValue = "OK"
        };

        var keys = new TestReportDataBuilder()
            .BuildMeasuredItems(record, Model())
            .Select(x => x.Key)
            .ToList();

        Assert.Contains("OpenVacuum", keys);
        Assert.Contains("OpenP2", keys);
        Assert.Contains("OpenEta", keys);
        Assert.Contains("VacPower", keys);
        Assert.Contains("VacCurrent", keys);
        // 全闭没有孔板，风量恒为 0 → 不应产生行
        Assert.DoesNotContain("VacQ", keys);
    }

    [Fact]
    public void BuildMeasuredItems_SkipsDerivedRowsWhenNotRecorded()
    {
        // 老记录：派生量全是 0，只应保留原有的三项全开 + 真空度
        var record = new TestRecord
        {
            RecId = "R2",
            ModelName = "REPORT-M",
            TestQ = 25,
            TestOpenPower = 690,
            TestOpenCurrent = 3.4,
            TestVacuum = 5.6,
            TestValue = "OK"
        };

        var keys = new TestReportDataBuilder()
            .BuildMeasuredItems(record, Model())
            .Select(x => x.Key)
            .ToList();

        Assert.Equal(new[] { "Q", "OpenPower", "OpenCurrent", "Vacuum" }, keys);
    }
}
