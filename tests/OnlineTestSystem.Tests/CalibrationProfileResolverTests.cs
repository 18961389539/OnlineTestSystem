using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 旧版电压口径：统一标定系数，不再按 150V 分界或电压选 Amend3a / Amend3b。
/// 所有电压共用同一套系数，实测电压仅随快照记录。
/// </summary>
public class CalibrationProfileResolverTests
{
    private static CalibrationProfile Profile(string key = CalibrationProfile.DefaultProfileKey)
        => new() { ProfileKey = key, StandardVoltage = 220 };

    [Theory]
    [InlineData(24, 24.1)]
    [InlineData(120, 119.8)]
    [InlineData(150, 150.2)]
    [InlineData(220, 219.5)]
    [InlineData(380, 381.0)]
    public void Resolve_AlwaysUsesSingleDefaultProfile_RegardlessOfVoltage(double referenceVoltage, double measuredVoltage)
    {
        var profile = Profile();
        profile.KP2 = 1.06;

        var selection = CalibrationProfileResolver.Resolve(profile, measuredVoltage, referenceVoltage);

        Assert.Equal(CalibrationProfile.DefaultProfileKey, selection.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.SingleProfile, selection.SelectionReason);
        Assert.Equal(referenceVoltage, selection.ReferenceVoltage);
        Assert.Equal(measuredVoltage, selection.MeasuredVoltage);
        Assert.False(string.IsNullOrWhiteSpace(selection.CalibrationVersion));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Resolve_InvalidMeasuredVoltage_IsRecordedAsNull(double? measured)
    {
        var selection = CalibrationProfileResolver.Resolve(Profile(), measured, 220);

        Assert.Null(selection.MeasuredVoltage);
        Assert.Equal(CalibrationProfile.DefaultProfileKey, selection.ProfileKey);
    }

    [Fact]
    public void Resolve_InvalidCoefficient_ThrowsCalibrationCoefficient()
    {
        var invalid = Profile();
        invalid.KP2 = 0;

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.Resolve(invalid));

        Assert.Equal(ConfigErrorCodes.CalibrationCoefficient, ex.Code);
        Assert.Contains(nameof(CalibrationProfile.KP2), ex.Message);
    }

    [Fact]
    public void Resolve_InvalidHoleFactors_ThrowsCalibrationCoefficient()
    {
        var invalid = Profile();
        invalid.HoleFactorsJson = "not json";

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.Resolve(invalid));

        Assert.Equal(ConfigErrorCodes.CalibrationCoefficient, ex.Code);
        Assert.Contains("hole factors", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildVersion_ChangesWhenCoefficientsChange()
    {
        var a = Profile();
        var b = Profile();
        b.KP2 = 1.06;

        Assert.NotEqual(
            CalibrationProfileResolver.BuildVersion(a),
            CalibrationProfileResolver.BuildVersion(b));
    }

    [Theory]
    [InlineData(120)]
    [InlineData(220)]
    public async Task Engine_UsesSameSingleProfileAtAllVoltages_AndFreezesSingleProfileSelection(double voltage)
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            EnableAcPowerSource = true,
            TestVoltage = voltage
        };
        var model = BuildModel(voltage);
        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;

        var profile = Profile();
        profile.KP2 = 1.12;

        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, profile);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(voltage, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        Assert.NotNull(spec);
        Assert.Equal(CalibrationProfile.DefaultProfileKey, spec!.CalibrationProfile);
        Assert.NotNull(spec.CalibrationSelection);
        Assert.Equal(CalibrationProfile.DefaultProfileKey, spec.CalibrationSelection!.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.SingleProfile, spec.CalibrationSelection.SelectionReason);
        Assert.Equal(voltage, spec.CalibrationSelection.ReferenceVoltage);
        Assert.NotNull(spec.CalibrationSelection.MeasuredVoltage);
        Assert.InRange(spec.CalibrationSelection.MeasuredVoltage!.Value, voltage * 0.99, voltage * 1.01);
        Assert.False(string.IsNullOrWhiteSpace(spec.CalibrationSelection.CalibrationVersion));
    }

    private static VacuumModelSetting BuildModel(double voltage)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "CAL-ENGINE",
            RotateVol = voltage,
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
