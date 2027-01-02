using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 多孔全曲线最大值计算（老程序 ComputeMaxValues/GetMaxAirFlowByCurve）
/// 与电参数采样聚合（老程序 GetAverageTestHandP；落库功率按标准 7.3.7.5 修正为 P1）。
/// </summary>
public class LegacyCurveAndAggregationTests
{
    [Fact]
    public void CalculateCurveMax_ReturnsQuadraticVertex()
    {
        // y = -0.1 * (x - 25)^2 + 100，顶点 (25, 100)
        double[] xs = { 0, 10, 20, 30, 40 };
        double[] ys = { 0, 77.5, 97.5, 97.5, 77.5 };
        double xm = 0;
        double ym = LegacyCurveCalculator.CalculateCurveMax(xs, ys, 4, ref xm);
        Assert.Equal(25.0, xm, 6);
        Assert.Equal(100.0, ym, 6);
    }

    [Fact]
    public void CalculateZeroCrossX_ReturnsLargerRoot()
    {
        // y = -(x - 20)(x - 60) = -x^2 + 80x - 1200，较大根 = 60
        double[] xs = { 0, 10, 20, 30, 40, 50 };
        double[] ys = { 0, -500, 0, 300, 400, 300 };
        double root = LegacyCurveCalculator.CalculateZeroCrossX(xs, ys, 5);
        Assert.Equal(60.0, root, 5);
    }

    [Fact]
    public void Compute_UseMaxRecord_TakesRawMaxima()
    {
        var points = new[]
        {
            new LegacyCurvePoint(50, 60.123, 300.456, 30),
            new LegacyCurvePoint(23, 45.0, 350.789, 40),
            new LegacyCurvePoint(0, 0, 0, 0)
        };

        var result = LegacyCurveCalculator.Compute(points, useMaxRecord: true);

        Assert.True(result.UsedMaxRecord);
        Assert.Equal(Math.Round(350.789, 1), result.MaxP2Cal, 6);
        Assert.Equal(Math.Round(60.123, 1), result.MaxFlowCal, 6);
    }

    [Fact]
    public void Compute_CurveFit_FallsBackToRawMaxWhenCurveFallsOutsideClamp()
    {
        // 三点/四点构造一个开口向下但顶点远高于实测最大 P2 的曲线数据，
        // 老程序规则：拟合值 > 实测最大 * 1.1 时回退实测最大。
        var points = new[]
        {
            new LegacyCurvePoint(50, 10, 100, 10),
            new LegacyCurvePoint(30, 30, 105, 30),
            new LegacyCurvePoint(20, 50, 102, 50),
            new LegacyCurvePoint(0, 0, 0, 0)
        };

        var result = LegacyCurveCalculator.Compute(points, useMaxRecord: false);

        Assert.False(result.UsedMaxRecord);
        Assert.True(result.MaxP2Cal <= 105 * 1.1 + 1e-9);
        Assert.True(result.MaxFlowCal <= 50 * 1.1 + 1e-9);
    }

    [Fact]
    public async Task Engine_ComputesCurveMaximaFromExecutedStepPoints()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            TestVoltage = 220
        };
        var model = BuildModel("CURVE-ENGINE");
        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var points = LegacyCurveCalculator.DeserializePoints(record!.CurvePointsJson);
        Assert.Equal(5, points.Count);
        Assert.Contains(points, x => Math.Abs(x.HoleSize - 50) < 1e-6);
        Assert.Contains(points, x => Math.Abs(x.HoleSize - 19) < 1e-6);
        Assert.Contains(points, x => Math.Abs(x.HoleSize - 16) < 1e-6);
        Assert.Contains(points, x => Math.Abs(x.HoleSize - 23) < 1e-6);
        Assert.Contains(points, x => Math.Abs(x.HoleSize) < 1e-6);

        // 曲线点就是各步骤落库值
        Assert.Contains(points, x => Math.Abs(x.TestQ - record.TestQ) < 1e-9
                                      && Math.Abs(x.TestP2 - record.TestOpenP2) < 1e-9
                                      && Math.Abs(x.TestEta - record.TestOpenEta) < 1e-9);

        var expected = LegacyCurveCalculator.Compute(points, useMaxRecord: false);
        Assert.Equal(expected.MaxP2Cal, record.MaxP2Cal, 6);
        Assert.Equal(expected.MaxFlowCal, record.MaxFlowCal, 6);
    }

    [Fact]
    public async Task Engine_ElectricalAggregation_MatchesLegacyPowerTrimAndLastSamples()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            TestVoltage = 220
        };
        var model = BuildModel("ELEC-AGG");
        model.EnableEta1Test = false;
        model.EnableEta2Test = false;
        model.EnableEta3Test = false;
        model.EnableVacTest = false;
        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;

        // 上电电压检查读 1 次、稳定等待读 1 次，随后正式 5 次：
        // 功率 [100, 900, 110, 120, 130] → 去最大 900/最小 100 → (110+120+130)/3 = 120
        // 电流/电压/频率取最后一拍：I=3.5A / V=224V / F=52Hz
        var meter = new SequenceElectricMeter(
            new ElectricReading(220, 3.0, 600, 50), // 上电电压检查
            new ElectricReading(220, 3.0, 600, 50), // 稳定阶段
            new ElectricReading(220, 3.1, 100, 50),
            new ElectricReading(221, 3.2, 900, 51),
            new ElectricReading(222, 3.3, 110, 52),
            new ElectricReading(223, 3.4, 120, 52),
            new ElectricReading(224, 3.5, 130, 52));

        var engine = new TestEngine(
            hw.IO, hw.Pressure, meter, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            DataQualityOptions = new DataQualityOptions { Enabled = false }
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.0, 600, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(3.5, record.TestOpenCurrent, 6);
        // 电参数聚合仍是去极值平均 120 W，但落库功率按标准 7.3.7.5 取修正后的输入功率 P1：
        // P1 = 120 × Dm^-0.5 × (Vrv/Vm)^2，Vm 取最后一拍 224V，额定 220V → Vrv/Vm=220/224。
        Assert.NotNull(engine.LastRawSample);
        double prh = 0.001 * (0.44 - 60 * (2.32 + 0.212 * 20 + 0.00028 * Math.Pow(20, 3)));
        double dM = ((101.3 + prh) / 101.3) * (293.0 / (273.0 + 20.0));
        double vrv = 220.0 / 224.0;
        double expectedPower = Math.Round(120.0 * Math.Pow(dM, -0.5) * Math.Pow(vrv, 2), 1);
        Assert.Equal(expectedPower, record!.TestOpenPower, 6);
        Assert.NotEqual(120.0, record.TestOpenPower);
        // B 法孔板风量直接由修正真空度算出，不再乘额外密度/电压因子。
        Assert.Equal(1.0, engine.LastRawSample.FlowCorrectionFactor, 9);
    }

    private static VacuumModelSetting BuildModel(string name)
    {
        var model = new VacuumModelSetting
        {
            ModelName = name,
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 1.0,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableEta2Test = true,
            EnableEta3Test = true,
            EnableVacTest = true,
            QTime = 1,
            EtaTime = 1,
            EtaTime2 = 1,
            EtaTime3 = 1,
            VacTime = 1,
            OpenHosize = 50,
            PHosize = 19,
            PHosize2 = 16,
            PHosize3 = 23,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0; limit.PowerHi = 1_000_000;
            limit.CurLo = 0; limit.CurHi = 1_000;
            limit.QLo = 0; limit.QHi = 1_000_000;
            limit.VacLo = 0; limit.VacHi = 1_000_000;
            limit.P2Lo = 0; limit.P2Hi = 1_000_000;
            limit.EfficLo = 0; limit.EfficHi = 1_000_000;
        }
        return model;
    }

    private sealed class SequenceElectricMeter(params ElectricReading[] readings) : IElectricMeter
    {
        private int _index;
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            int index = Interlocked.Increment(ref _index) - 1;
            return Task.FromResult<ElectricReading?>(readings[Math.Min(index, readings.Length - 1)]);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
