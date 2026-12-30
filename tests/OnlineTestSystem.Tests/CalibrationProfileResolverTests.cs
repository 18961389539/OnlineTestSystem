using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 标定档统一选择规则：程控供电按配方试验电压选档（不受上电前 0V 影响），
/// 外部供电按稳定后有效实测电压选档，显式绑定固定使用指定档，无效电压禁止自动选档。
/// </summary>
public class CalibrationProfileResolverTests
{
    private static CalibrationProfile Amend3a() => new() { ProfileKey = "Amend3a", StandardVoltage = 220 };
    private static CalibrationProfile Amend3b() => new() { ProfileKey = "Amend3b", StandardVoltage = 120 };

    private static VacuumModelSetting Model(double voltage, string binding = "") => new()
    {
        ModelName = "CAL-TEST",
        RotateVol = voltage,
        CalibrationProfileKey = binding,
        EnableOpenTest = true,
        EnableVacTest = false,
        QTime = 1,
        OpenHosize = 50,
        NgTime = 1
    };

    [Fact]
    public void Resolve_ProgrammableAc_120V_WithInitialZeroVoltage_SelectsLowProfile()
    {
        var model = Model(120);

        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b(),
            measuredVoltage: 0);

        Assert.Equal("Amend3b", selection.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.ProgrammableAcRecipeVoltage, selection.SelectionReason);
        Assert.Equal(120, selection.ReferenceVoltage);
        Assert.Null(selection.MeasuredVoltage);
        Assert.False(string.IsNullOrWhiteSpace(selection.CalibrationVersion));
    }

    [Fact]
    public void Resolve_ProgrammableAc_220V_WithInitialZeroVoltage_SelectsHighProfile()
    {
        var model = Model(220);

        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b(),
            measuredVoltage: 0);

        Assert.Equal("Amend3a", selection.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.ProgrammableAcRecipeVoltage, selection.SelectionReason);
        Assert.Equal(220, selection.ReferenceVoltage);
        Assert.Null(selection.MeasuredVoltage);
    }

    [Theory]
    [InlineData(24, "Amend3b")]
    [InlineData(120, "Amend3b")]
    [InlineData(150, "Amend3b")]
    [InlineData(220, "Amend3a")]
    public void Resolve_ProgrammableDc_UsesRecipeVoltageToSelectProfile(double voltage, string expected)
    {
        var model = Model(voltage);
        model.PowerSupplyType = PowerSupplyType.Dc;

        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableDc, Amend3a(), Amend3b(),
            measuredVoltage: 0);

        Assert.Equal(expected, selection.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.ProgrammableDcRecipeVoltage, selection.SelectionReason);
        Assert.Equal(voltage, selection.ReferenceVoltage);
    }

    [Fact]
    public void Resolve_ExplicitBinding_UsesBoundProfileAndFreezesVersion()
    {
        var model = Model(220, binding: "amend3b");
        var amend3b = Amend3b();

        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), amend3b);

        Assert.Equal("Amend3b", selection.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.ExplicitBinding, selection.SelectionReason);
        Assert.Equal(CalibrationProfileResolver.BuildVersion(amend3b), selection.CalibrationVersion);
    }

    [Fact]
    public void Resolve_ExplicitBinding_MissingProfile_ThrowsConfigurationError()
    {
        var model = Model(220, binding: "Amend3x");

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.Resolve(
                model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b()));

        Assert.Equal(ConfigErrorCodes.ProfileNotFound, ex.Code);
        Assert.Contains("Amend3x", ex.Message);
    }

    [Fact]
    public void Resolve_ExplicitBinding_InvalidProfileCoefficients_ThrowsConfigurationError()
    {
        var model = Model(120, binding: "Amend3b");
        var invalid = Amend3b();
        invalid.KP2 = 0;

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.Resolve(
                model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), invalid));

        Assert.Equal(ConfigErrorCodes.CalibrationCoefficient, ex.Code);
        Assert.Contains(nameof(CalibrationProfile.KP2), ex.Message);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-10.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Resolve_Programmable_InvalidRecipeVoltage_ThrowsConfigurationError(double voltage)
    {
        var model = Model(voltage);

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.Resolve(
                model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b()));

        Assert.Equal(ConfigErrorCodes.CalibrationSelectionUnknown, ex.Code);
        Assert.Contains(model.ModelName, ex.Message);
    }

    [Fact]
    public void VerifyAfterStabilization_RecordsMeasuredVoltage()
    {
        var model = Model(120);
        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b());

        var verified = CalibrationProfileResolver.VerifyAfterStabilization(selection, model, 119.8);

        Assert.Equal(119.8, verified.MeasuredVoltage);
        Assert.Equal("Amend3b", verified.ProfileKey);
    }

    [Fact]
    public void VerifyAfterStabilization_MeasuredVoltageOutsideTolerance_ThrowsConfigurationError()
    {
        var model = Model(120);
        model.VoltageTolerancePct = 1.0;
        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b());

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.VerifyAfterStabilization(selection, model, 220));

        Assert.Equal(ConfigErrorCodes.CalibrationSelectionUnknown, ex.Code);
        Assert.Contains(model.ModelName, ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    public void VerifyAfterStabilization_InvalidMeasuredVoltage_ThrowsConfigurationError(double? measured)
    {
        var model = Model(120);
        var selection = CalibrationProfileResolver.Resolve(
            model, CalibrationSupplyMode.ProgrammableAc, Amend3a(), Amend3b());

        var ex = Assert.Throws<TestConfigurationException>(() =>
            CalibrationProfileResolver.VerifyAfterStabilization(selection, model, measured));

        Assert.Equal(ConfigErrorCodes.CalibrationSelectionUnknown, ex.Code);
    }

    [Fact]
    public void SelectByVoltage_InvalidVoltage_ThrowsInsteadOfFallingBackToAmend3a()
    {
        var ex = Assert.Throws<TestConfigurationException>(() =>
            AirParaCalculator.SelectCalibrationProfile(0, Amend3a(), Amend3b()));

        Assert.Equal(ConfigErrorCodes.CalibrationSelectionUnknown, ex.Code);
    }

    [Fact]
    public void BuildVersion_ChangesWhenCoefficientsChange()
    {
        var a = Amend3a();
        var b = Amend3a();
        b.KP2 = 1.06;

        Assert.NotEqual(
            CalibrationProfileResolver.BuildVersion(a),
            CalibrationProfileResolver.BuildVersion(b));
    }

    [Theory]
    [InlineData(120, "Amend3b")]
    [InlineData(220, "Amend3a")]
    public async Task Engine_ProgrammableAc_WithInitialZeroVoltage_SelectsRecipeVoltageProfileAndFreezesSelection(
        double voltage, string expectedProfile)
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildModel(voltage);
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        // 上电前电压为 0V（真实程控供电场景）；选档必须依据配方试验电压而不是 0V
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        Assert.NotNull(spec);
        Assert.Equal(expectedProfile, spec!.CalibrationProfile);
        Assert.NotNull(spec.CalibrationSelection);
        Assert.Equal(expectedProfile, spec.CalibrationSelection!.ProfileKey);
        Assert.Equal(CalibrationSelectionReasons.ProgrammableAcRecipeVoltage, spec.CalibrationSelection.SelectionReason);
        Assert.Equal(voltage, spec.CalibrationSelection.ReferenceVoltage);
        Assert.NotNull(spec.CalibrationSelection.MeasuredVoltage);
        Assert.InRange(spec.CalibrationSelection.MeasuredVoltage!.Value, voltage * 0.99, voltage * 1.01);
        Assert.False(string.IsNullOrWhiteSpace(spec.CalibrationSelection.CalibrationVersion));
    }

    [Fact]
    public async Task Engine_ExplicitBinding_WithInitialZeroVoltage_UsesBoundProfileAndFreezesSelection()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildModel(220);
        model.CalibrationProfileKey = "Amend3b";
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson);
        Assert.NotNull(spec);
        Assert.Equal("Amend3b", spec!.CalibrationProfile);
        Assert.Equal(CalibrationSelectionReasons.ExplicitBinding, spec.CalibrationSelection?.SelectionReason);
        Assert.Equal("Amend3b", spec.CalibrationSelection?.ProfileKey);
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
            FrequencyTolerancePct = 1.0,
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
