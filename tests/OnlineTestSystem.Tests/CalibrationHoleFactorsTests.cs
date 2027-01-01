using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 按孔径的真空度系数（HoleFactorsJson）：解析/校验/取用/版本指纹/试算预览。
/// </summary>
public class CalibrationHoleFactorsTests
{
    private static CalibrationProfile Profile(string json = "", double kShutH = 1.0) => new()
    {
        ProfileKey = "Amend3a",
        StandardVoltage = 220,
        KShutH = kShutH,
        HoleFactorsJson = json
    };

    [Fact]
    public void Serialize_ThenParse_RoundTripsAndSortsByHoleSize()
    {
        string json = CalibrationHoleFactors.Serialize(new[]
        {
            new CalibrationHoleFactor(50, 1.37),
            new CalibrationHoleFactor(0, 1.0),
            new CalibrationHoleFactor(23, 1.182)
        });

        Assert.True(CalibrationHoleFactors.TryParse(json, out var factors, out string? error));
        Assert.Null(error);
        Assert.Equal(new[] { 0d, 23d, 50d }, factors.Select(x => x.HoleSizeMm).ToArray());
        Assert.Equal(1.37, factors[^1].Factor, 6);
        Assert.Equal(json, CalibrationHoleFactors.Serialize(factors));
    }

    [Fact]
    public void Serialize_Empty_IsEmptyString()
    {
        Assert.Equal(string.Empty, CalibrationHoleFactors.Serialize(Array.Empty<CalibrationHoleFactor>()));
        Assert.True(CalibrationHoleFactors.TryParse(string.Empty, out var factors, out _));
        Assert.Empty(factors);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[{\"HoleSizeMm\":-1,\"Factor\":1}]")]
    [InlineData("[{\"HoleSizeMm\":10,\"Factor\":0}]")]
    [InlineData("[{\"HoleSizeMm\":10,\"Factor\":-2}]")]
    [InlineData("[{\"HoleSizeMm\":10.0,\"Factor\":1.1},{\"HoleSizeMm\":10.0000001,\"Factor\":1.2}]")]
    public void TryParse_RejectsInvalidOrDuplicateEntries(string json)
    {
        Assert.False(CalibrationHoleFactors.TryParse(json, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Resolve_UsesExplicitHoleEntry()
    {
        var profile = Profile(CalibrationHoleFactors.Serialize(new[]
        {
            new CalibrationHoleFactor(50, 1.37),
            new CalibrationHoleFactor(19, 1.109)
        }));

        Assert.Equal(1.37, CalibrationHoleFactors.Resolve(profile, 50), 6);
        Assert.Equal(1.109, CalibrationHoleFactors.Resolve(profile, 19), 6);
        Assert.Equal(1.37, CalibrationHoleFactors.Resolve(profile, 50.0000001), 6);
    }

    [Fact]
    public void Resolve_UnconfiguredNonClosedHole_IsOne()
    {
        var profile = Profile(kShutH: 2.0);
        Assert.Equal(1.0, CalibrationHoleFactors.Resolve(profile, 23), 6);
    }

    [Fact]
    public void Resolve_ClosedHole_FallsBackToKShutH_UnlessConfiguredExplicitly()
    {
        var fallback = Profile(kShutH: 1.03);
        Assert.Equal(1.03, CalibrationHoleFactors.Resolve(fallback, 0), 6);

        var explicitClosed = Profile(
            CalibrationHoleFactors.Serialize(new[] { new CalibrationHoleFactor(0, 1.2) }),
            kShutH: 1.03);
        Assert.Equal(1.2, CalibrationHoleFactors.Resolve(explicitClosed, 0), 6);
    }

    [Fact]
    public void BuildVersion_ChangesWhenHoleFactorsChange()
    {
        var a = Profile(CalibrationHoleFactors.Serialize(new[] { new CalibrationHoleFactor(50, 1.0) }));
        var b = Profile(CalibrationHoleFactors.Serialize(new[] { new CalibrationHoleFactor(50, 1.1) }));

        Assert.NotEqual(
            CalibrationProfileResolver.BuildVersion(a),
            CalibrationProfileResolver.BuildVersion(b));
    }

    [Fact]
    public void ValidateProfile_RejectsInvalidHoleFactorsJson()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "HOLE-BAD",
            RotateVol = 220,
            CalibrationProfileKey = "Amend3a"
        };
        var bad = Profile("not json");

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.Resolve(bad));
        Assert.Equal(ConfigErrorCodes.CalibrationCoefficient, ex.Code);
    }

    [Fact]
    public void Apply_WithHoleSize_RecomputesVacuumFlowP2AndEtaFromRawValues()
    {
        var profile = Profile(CalibrationHoleFactors.Serialize(new[] { new CalibrationHoleFactor(50, 2.0) }));
        var sample = new CalibrationRawSample(
            Flow_Ls: 10,
            Flow_M3Min: 0.6,
            Power: 100,
            Current: 1,
            RawP2: 50,
            RawEta: 50,
            CorrectH: 10,
            FlowUnit: FlowUnit.LiterPerSecond,
            HoleSizeMm: 50);

        var applied = CalibrationMath.Apply(profile, sample);

        double expectedH = 20;
        double expectedQ = AirParaCalculator.ComputeFlowLps(50, expectedH);
        double expectedP2 = expectedH * expectedQ;
        Assert.Equal(Math.Round(expectedH, 2), applied.Vacuum, 6);
        Assert.Equal(Math.Round(expectedQ, 3), applied.Flow, 6);
        Assert.Equal(Math.Round(expectedP2, 3), applied.InletPower, 6);
        Assert.Equal(Math.Round(expectedP2 / 100 * 100, 3), applied.Efficiency, 6);
        // 功率、电流不乘孔径系数
        Assert.Equal(Math.Round(100d, 3), applied.Power, 6);
        Assert.Equal(Math.Round(1d, 2), applied.Current, 6);
    }

    [Fact]
    public async Task Engine_OpenStep_AppliesPerHoleFactorAndMatchesPreviewSample()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildModel();
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var profile = Profile(CalibrationHoleFactors.Serialize(new[] { new CalibrationHoleFactor(50, 2.0) }));
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, profile, Profile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.NotNull(engine.LastRawSample);
        Assert.Equal(50, engine.LastRawSample!.HoleSizeMm);

        // 预览按同一份标定档（50mm → 2.0）重算应还原引擎实际记录值
        var applied = CalibrationMath.Apply(profile, engine.LastRawSample);
        Assert.Equal(record!.TestOpenVac, applied.Vacuum, 6);
        Assert.Equal(record.TestQ, Math.Round(applied.Flow, 2), 6);
        Assert.Equal(record.TestOpenP2, Math.Round(applied.InletPower, 2), 6);
        Assert.Equal(record.TestOpenEta, Math.Round(applied.Efficiency, 2), 6);

        // 系数确实乘进了压力：记录真空度应约为未乘系数原始值的 2 倍
        Assert.True(record.TestOpenVac > engine.LastRawSample.CorrectH * 1.9,
            $"factor not applied: vac={record.TestOpenVac}, rawH={engine.LastRawSample.CorrectH}");
    }

    [Fact]
    public void Apply_WithoutHoleSize_KeepsLegacySampleBehaviour()
    {
        var profile = Profile();
        var sample = new CalibrationRawSample(10, 0.6, 100, 1, 50, 50, 10);

        var applied = CalibrationMath.Apply(profile, sample);

        Assert.Equal(Math.Round(10d, 2), applied.Vacuum, 6);
        Assert.Equal(Math.Round(10d, 3), applied.Flow, 6);
        Assert.Equal(Math.Round(50d, 3), applied.InletPower, 6);
        Assert.Equal(Math.Round(50d, 3), applied.Efficiency, 6);
    }

    private static VacuumModelSetting BuildModel()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "HOLE-ENGINE",
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 1.0,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0;
            limit.PowerHi = 1_000_000;
            limit.CurLo = 0;
            limit.CurHi = 1_000;
            limit.QLo = 0;
            limit.QHi = 1_000_000;
            limit.VacLo = 0;
            limit.VacHi = 1_000_000;
            limit.P2Lo = 0;
            limit.P2Hi = 1_000_000;
            limit.EfficLo = 0;
            limit.EfficHi = 1_000_000;
        }
        return model;
    }
}
