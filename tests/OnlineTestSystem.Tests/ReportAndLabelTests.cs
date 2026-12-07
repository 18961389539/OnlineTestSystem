using System.Text;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class ReportAndLabelTests
{
    private static TestRecord SampleRecord(string? specJson = null) => new()
    {
        RecId = "20261204230000",
        Sn = "SN-0001",
        ModelName = "C3003-B3",
        LineNum = 1,
        AddTime = new DateTime(2026, 12, 4, 23, 0, 0),
        Unit = "L/s",
        TestQ = 55.5,
        TestOpenPower = 600,
        TestOpenCurrent = 2.5,
        ExportP = 120,
        ExportEta = "20",
        TestVacuum = 12,
        TestValue = "OK",
        EnvTempC = 21.5,
        EnvHumiRh = 48,
        EnvPressureKpa = 101.2,
        SpecSnapshotJson = specJson ?? string.Empty
    };

    private static VacuumModelSetting Model(double qHi = 100) => new()
    {
        ModelName = "C3003-B3",
        QLo = 0,
        QHi = qHi,
        OpenPowerLo = 0,
        OpenPowerHi = 800,
        OpenCurLo = 0,
        OpenCurHi = 10,
        P2Lo = 0,
        P2Hi = 900,
        EfficLo = 10,
        EfficHi = 90,
        VacuumLo = 0,
        VacuumHi = 50
    };

    [Fact]
    public void SpecSnapshot_RoundTrips_AndKeepsSteps()
    {
        var json = SpecSnapshot.From(Model(), new CalibrationProfile { ProfileKey = "Amend3a" }, "Sensor").ToJson();

        var parsed = SpecSnapshot.TryParse(json);

        Assert.NotNull(parsed);
        Assert.Equal("C3003-B3", parsed!.ModelName);
        Assert.Equal("Amend3a", parsed.CalibrationProfile);
        Assert.Equal("Sensor", parsed.EnvironmentSource);
        Assert.True(parsed.HasStep("Open"));
        Assert.False(parsed.HasStep("Eta1"));
        Assert.True(parsed.HasStep("Vac"));
        Assert.Equal(100, parsed.QHi);
        Assert.True(parsed.HasAlgorithmCaliber);
        Assert.Equal(60, parsed.DcVoltageThreshold);
    }

    [Fact]
    public void SpecSnapshot_DistinguishesMissingCaliberFromZero()
    {
        // v2 之前的老记录没有口径三项：必须解析成 null（HasAlgorithmCaliber=false），
        // 不能变成 0/false —— 否则「没记录」与「阈值就是 0」在统计里无法区分。
        const string legacyJson =
            """{"ModelName":"OLD","CalibrationProfile":"Amend3a","Steps":"Open,Vac","QLo":40,"QHi":60}""";
        var legacy = SpecSnapshot.TryParse(legacyJson);

        Assert.NotNull(legacy);
        Assert.False(legacy!.HasAlgorithmCaliber);
        Assert.Null(legacy.LegacyDivideMaxHBy3);
        Assert.Null(legacy.DcVoltageThreshold);
        Assert.Null(legacy.DcSeriesMultiplier);
        Assert.Equal("?|?|?", legacy.AlgorithmCaliberKey);

        // 显式写 0 是合法口径（DC 阈值 0 = 从不缩放），与「缺字段」必须给出不同的键
        const string zeroJson =
            """{"ModelName":"ZERO","Steps":"Open","LegacyDivideMaxHBy3":false,"DcVoltageThreshold":0,"DcSeriesMultiplier":1}""";
        var zero = SpecSnapshot.TryParse(zeroJson);

        Assert.NotNull(zero);
        Assert.True(zero!.HasAlgorithmCaliber);
        Assert.Equal(0, zero.DcVoltageThreshold);
        Assert.NotEqual(legacy.AlgorithmCaliberKey, zero.AlgorithmCaliberKey);
    }

    [Fact]
    public void SpecSnapshot_TryParse_ReturnsNullForBrokenJson()
    {
        Assert.Null(SpecSnapshot.TryParse("not json"));
        Assert.Null(SpecSnapshot.TryParse(""));
        Assert.Null(SpecSnapshot.TryParse(null));
    }

    [Fact]
    public void SpecSnapshot_EmptySourceDoesNotClaimMeasuredQuality()
    {
        var snapshot = SpecSnapshot.From(Model(), new CalibrationProfile { ProfileKey = "Amend3a" });
        Assert.Equal(string.Empty, snapshot.EnvironmentSource);
        Assert.Equal(string.Empty, snapshot.EnvironmentQuality);
    }

    [Fact]
    public void Builder_OmitsEnvironmentMeasurements_WhenSourceIsDefault()
    {
        var snapshot = SpecSnapshot.From(
            Model(),
            new CalibrationProfile { ProfileKey = "Amend3a" },
            new EnvironmentReading(20.0, 60.0, 101.3, "Default", EnvironmentDataQuality.Default, "Temperature,Humidity,Pressure")).ToJson();

        var record = SampleRecord(snapshot);
        record.EnvTempC = 20.0;
        record.EnvHumiRh = 60.0;
        record.EnvPressureKpa = 101.3;

        var data = new TestReportDataBuilder().Build(record, Model(), ReportTexts.Default);

        Assert.Null(data.EnvTempC);
        Assert.Null(data.EnvHumiRh);
        Assert.Null(data.EnvPressureKpa);
    }

    [Fact]
    public void Builder_PrefersSnapshotOverCurrentModel()
    {
        var snapshot = SpecSnapshot.From(Model(qHi: 60), new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

        var data = new TestReportDataBuilder().Build(SampleRecord(snapshot), Model(qHi: 999), ReportTexts.Default);

        Assert.True(data.LimitsFromSnapshot);
        Assert.Equal("Amend3a", data.CalibrationProfile);
        // 快照启用 Open + Vac：3 个全开项 + 1 个真空项
        Assert.Equal(4, data.Rows.Count);
        var flow = Assert.Single(data.Rows, x => x.Key == "Q");
        Assert.Equal("60", flow.Hi);
        Assert.Equal(JudgementStatus.Ok, flow.Status);
        Assert.Empty(data.NgItems);
        Assert.Equal(21.5, data.EnvTempC);
    }

    [Fact]
    public void Builder_FallsBackToModel_WhenRecordHasNoSnapshot()
    {
        var data = new TestReportDataBuilder().Build(SampleRecord(), Model(qHi: 50), ReportTexts.Default);

        Assert.False(data.LimitsFromSnapshot);
        var flow = Assert.Single(data.Rows, x => x.Key == "Q");
        Assert.Equal("50", flow.Hi);
        Assert.Equal(JudgementStatus.Ng, flow.Status);
        Assert.Single(data.NgItems);
    }

    [Fact]
    public void Builder_InfersStepsForLegacyRecord()
    {
        var record = SampleRecord();
        record.TestQ = 0;
        record.TestOpenPower = 0;
        record.TestOpenCurrent = 0;
        record.ExportP = 0;
        record.TestVacuum = 8;

        var data = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);

        Assert.Single(data.Rows);
        Assert.Equal("Vacuum", data.Rows[0].Key);
        Assert.False(data.LimitsFromSnapshot);
        Assert.Equal("—", data.Rows[0].RangeText);
    }

    [Fact]
    public void PdfReport_GeneratesFile_WithEmbeddedChineseFont()
    {
        var snapshot = SpecSnapshot.From(Model(), new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
        var data = new TestReportDataBuilder().Build(SampleRecord(snapshot), null, ChineseTexts);

        string path = Environment.GetEnvironmentVariable("OTS_REPORT_OUT")
                      ?? Path.Combine(Path.GetTempPath(), $"ots-report-{Guid.NewGuid():N}.pdf");
        bool keep = Environment.GetEnvironmentVariable("OTS_REPORT_OUT") != null;
        try
        {
            new PdfReportGenerator().Generate(data, ChineseTexts, path);

            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 3000, $"PDF too small: {bytes.Length} bytes");
            Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));

            // 中文字体必须以子集形式嵌入，否则报告里的汉字会变成方框。
            string raw = Encoding.Latin1.GetString(bytes);
            Assert.True(raw.Contains("YaHei", StringComparison.OrdinalIgnoreCase)
                        || raw.Contains("SimHei", StringComparison.OrdinalIgnoreCase)
                        || raw.Contains("SimSun", StringComparison.OrdinalIgnoreCase),
                "PDF does not embed a CJK font; Chinese text would render as boxes.");
        }
        finally
        {
            if (!keep && File.Exists(path)) File.Delete(path);
        }
    }

    private static readonly ReportTexts ChineseTexts = new(
        Title: "产品性能测试报告",
        ReportNo: "报告编号",
        ProductInfo: "产品信息",
        TestConditions: "测试条件",
        Measurements: "测量结果",
        Conclusion: "判定结论",
        Remarks: "备注",
        Signature: "签署",
        Sn: "产品序列号",
        Model: "机型",
        Line: "线体",
        TestTime: "测试时间",
        Result: "结果",
        Temperature: "温度",
        Humidity: "湿度",
        Pressure: "大气压",
        Calibration: "标定档",
        Item: "项目",
        ItemFlow: "风量",
        ItemPower: "输入功率",
        ItemCurrent: "开电流",
        ItemP2: "吸入功率",
        ItemEfficiency: "效率",
        ItemVacuum: "最大真空度",
        Value: "实测值",
        Unit: "单位",
        Limits: "上下限",
        Judgement: "判定",
        Pass: "合格",
        Fail: "不合格",
        NotJudged: "—",
        Operator: "操作员",
        Inspector: "检验员",
        Approver: "审核",
        Date: "日期",
        GeneratedBy: "生成时间",
        Page: "第 ",
        PageSuffix: " 页",
        SpecNote: "限值取自测试时的规格快照。",
        LegacySpecNote: "该记录无规格快照，限值取当前机型设置。",
        NoNg: "全部项目在限值内。",
        NgPrefix: "超差项：",
        UnitWatt: "W",
        UnitAmp: "A",
        UnitPercent: "%",
        UnitKpa: "kPa");
}
