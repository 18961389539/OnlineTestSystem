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
        Assert.True(parsed.LegacyDivideMaxHBy3);
    }

    [Fact]
    public void SpecSnapshot_AlgorithmCaliberKey_DistinguishesVacuumCaliber()
    {
        var divided = SpecSnapshot.TryParse("""{"ModelName":"A","LegacyDivideMaxHBy3":true}""")!;
        var rawMax = SpecSnapshot.TryParse("""{"ModelName":"B","LegacyDivideMaxHBy3":false}""")!;

        Assert.NotEqual(divided.AlgorithmCaliberKey, rawMax.AlgorithmCaliberKey);
    }

    [Fact]
    public void SpecSnapshot_FreezesOrificePlateThicknessAndSeparatesCaliberKey()
    {
        var defaultModel = Model();
        var thickModel = Model();
        thickModel.OrificePlateThicknessMm = 3.5;

        var defaultSnap = SpecSnapshot.From(defaultModel, new CalibrationProfile { ProfileKey = "BoxB" });
        var thickSnap = SpecSnapshot.From(thickModel, new CalibrationProfile { ProfileKey = "BoxB" });
        var legacy = SpecSnapshot.TryParse("""{"ModelName":"OLD","LegacyDivideMaxHBy3":true}""")!;

        Assert.Equal(2.0, defaultSnap.OrificePlateThicknessMm);
        Assert.Equal(3.5, thickSnap.OrificePlateThicknessMm);
        Assert.Equal(2.0, legacy.OrificePlateThicknessMm);
        Assert.NotEqual(defaultSnap.AlgorithmCaliberKey, thickSnap.AlgorithmCaliberKey);
        Assert.Equal(3.5, SpecSnapshot.TryParse(thickSnap.ToJson())!.OrificePlateThicknessMm);
    }

    [Fact]
    public void SpecSnapshot_AlgorithmCaliberKey_SeparatesLegacyAndStandardFormulaVersions()
    {
        var legacy = SpecSnapshot.TryParse("""{"ModelName":"OLD","LegacyDivideMaxHBy3":true}""")!;
        var current = SpecSnapshot.From(
            new VacuumModelSetting { ModelName = "NEW", LegacyDivideMaxHBy3 = true },
            new CalibrationProfile { ProfileKey = "Amend3a" });

        Assert.Equal(string.Empty, legacy.FormulaVersion);
        Assert.Equal(SpecSnapshot.CurrentFormulaVersion, current.FormulaVersion);
        Assert.NotEqual(legacy.AlgorithmCaliberKey, current.AlgorithmCaliberKey);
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

        var data = new TestReportDataBuilder().Build(record, ReportTexts.Default);

        Assert.Null(data.EnvTempC);
        Assert.Null(data.EnvHumiRh);
        Assert.Null(data.EnvPressureKpa);
        // v3.7：测试条件表不再把默认值冒充实测值，但环境明细仍随报告输出，
        // 明确写出原始值、实际使用值与「默认值已参与计算」标记。
        Assert.NotNull(data.Environment);
        Assert.True(data.Environment!.UsesFallback);
        Assert.Contains("DEFAULT VALUE USED IN CALCULATION", data.Environment.Summary);
    }

    [Fact]
    public void Builder_UsesFrozenSnapshotLimits()
    {
        var snapshot = SpecSnapshot.From(Model(qHi: 60), new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();

        var data = new TestReportDataBuilder().Build(SampleRecord(snapshot), ReportTexts.Default);

        Assert.Equal("Amend3a", data.CalibrationProfile);
        // 快照启用 Open + Vac：两个步骤的全部测量项都进入报告（含真实 0 值）
        Assert.Equal(12, data.Rows.Count);
        var flow = Assert.Single(data.Rows, x => x.Key == "Q");
        Assert.Equal("60", flow.Hi);
        Assert.Equal(JudgementStatus.Ok, flow.Status);
        Assert.Empty(data.NgItems);
        Assert.Equal(21.5, data.EnvTempC);
    }

    [Fact]
    public void Builder_NoSnapshot_ReturnsNoRows()
    {
        var data = new TestReportDataBuilder().Build(SampleRecord(), ReportTexts.Default);

        Assert.Empty(data.Rows);
    }

    [Fact]
    public void PdfReport_GeneratesFile_WithEmbeddedChineseFont()
    {
        var snapshot = SpecSnapshot.From(Model(), new CalibrationProfile { ProfileKey = "Amend3a" }).ToJson();
        var data = new TestReportDataBuilder().Build(SampleRecord(snapshot), ChineseTexts);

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
        ItemVacuum: "全闭真空度",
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
        NoNg: "全部项目在限值内。",
        NgPrefix: "超差项：",
        UnitWatt: "W",
        UnitAmp: "A",
        UnitPercent: "%",
        UnitKpa: "kPa");
}
