using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 旧版 AirPerformanceTestSystem 电压口径回归：
/// 全局试验电压 + 直流补偿/小数位 + 启动偏差确认 + 上电 &lt;1V 重试 + 无采样期容差中止。
/// </summary>
public class LegacyVoltageLogicTests
{
    [Fact]
    public void SupplyController_ComputeDcOutputVoltage_AddsCompensationAndTruncatesToDecimalPlaces()
    {
        var settings = new AppRuntimeSettings
        {
            TestVoltage = 24,
            DcVoltageCompensation = 0.55,
            DcVoltageDecimalPlaces = 1
        };

        // 旧版 (ushort)(fV * 10^小数位) 为截断，不是四舍五入：24.55 → 24.5
        Assert.Equal(24.5, SupplyController.ComputeDcOutputVoltage(24, settings), 6);

        settings.DcVoltageDecimalPlaces = 0;
        Assert.Equal(24, SupplyController.ComputeDcOutputVoltage(24, settings), 6);

        settings.DcVoltageDecimalPlaces = 2;
        Assert.Equal(24.55, SupplyController.ComputeDcOutputVoltage(24, settings), 6);

        settings.DcVoltageCompensation = -0.05;
        Assert.Equal(23.95, SupplyController.ComputeDcOutputVoltage(24, settings), 6);
    }

    [Fact]
    public async Task Engine_DcRecipe_AppliesGlobalVoltageCompensationAndDecimalPlaces()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            EnablePowerSupply = true,
            TestVoltage = 24,
            DcVoltageCompensation = 0.55,
            DcVoltageDecimalPlaces = 1
        };
        var model = BuildModel(PowerSupplyType.Dc);
        model.CurrentLimitA = 10;
        await hw.ApplySettingsAsync(settings, 24.5);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(24.5, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // PSU 实际设定 = 试验电压 24 + 补偿 0.55，按 1 位小数截断 → 24.5；限流按配方下发 10 A
        Assert.Equal(24.5, hw.MockState.PowerSupplyVoltageSetpoint, 6);
        Assert.Equal(10, hw.MockState.PowerSupplyCurrentSetpoint, 6);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson)!;
        Assert.Equal(24, spec.Supply.SetVoltage);
        Assert.Equal(24, spec.TestVoltage);
        Assert.InRange(spec.Supply.MeasuredVoltage!.Value, 24.1, 24.9);
    }

    [Fact]
    public async Task Engine_PowerOnBelowOneVolt_RetryOnce_ContinuesWhenConfirmed()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true, TestVoltage = 220 };
        var model = BuildModel(PowerSupplyType.Ac);
        await hw.ApplySettingsAsync(settings, 220);

        var electric = new SequenceElectricMeter(
            new ElectricReading(0.2, 0, 0, 50),          // power-on first read: <1V
            new ElectricReading(220, 3.45, 690, 50));    // retry + all later reads

        var engine = new TestEngine(hw.IO, hw.Pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        int retryPrompts = 0;
        engine.ConfirmPowerOnRetryAsync += () =>
        {
            retryPrompts++;
            return Task.FromResult(true);
        };
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0.2, 0, 0, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(1, retryPrompts);
    }

    [Fact]
    public async Task Engine_PowerOnBelowOneVolt_RetryDeclined_AbortsTest()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true, TestVoltage = 220 };
        var model = BuildModel(PowerSupplyType.Ac);
        await hw.ApplySettingsAsync(settings, 220);

        var electric = new SequenceElectricMeter(new ElectricReading(0.2, 0, 0, 50));
        var engine = new TestEngine(hw.IO, hw.Pressure, electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.ConfirmPowerOnRetryAsync += () => Task.FromResult(false);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(0.2, 0, 0, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.True(engine.CurrentSnapshot.Phase is TestPhase.Failed or TestPhase.Unsafe);
        Assert.False(hw.MockState.IsOutputOn(hw.MockState.IoMap.AcSupply));
    }

    [Fact]
    public async Task Engine_UsesGlobalTestVoltage_NotModelVoltage()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnablePowerSupply = true, TestVoltage = 230 };
        // 配方里的旧电压字段故意写不同值：旧版口径下应被忽略。
        var model = BuildModel(PowerSupplyType.Dc);
        model.RotateVol = 120;
        await hw.ApplySettingsAsync(settings, settings.TestVoltage);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(230, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(230, hw.MockState.PowerSupplyVoltageSetpoint);
        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson)!;
        Assert.Equal(230, spec.TestVoltage);
        Assert.Equal(230, spec.Supply.SetVoltage);
    }

    [Fact]
    public void SupplyPlan_CurrentLimit_DefaultsToDeviceMaximumAndHonorsRecipeValue()
    {
        var ac = BuildModel(PowerSupplyType.Ac);
        Assert.Equal(30, ac.EffectiveCurrentLimitA);
        Assert.Equal(30, SupplyPlanResolver.Default.ResolveSupplyPlan(
            ac, HardwareAvailability.RecipeOnly, 220).CurrentLimitA);

        ac.CurrentLimitA = 12.5;
        Assert.Equal(12.5, SupplyPlanResolver.Default.ResolveSupplyPlan(
            ac, HardwareAvailability.RecipeOnly, 220).CurrentLimitA);

        var dc = BuildModel(PowerSupplyType.Dc);
        Assert.Equal(20, dc.EffectiveCurrentLimitA);

        // 电池产品强制直流：即使原始供电类型写交流，默认限流也必须是直流设备最大值 20 A。
        dc.IsBatteryProduct = true;
        dc.PowerSupplyType = PowerSupplyType.Ac;
        dc.CurrentLimitA = 0;
        Assert.Equal(20, dc.EffectiveCurrentLimitA);
    }

    [Fact]
    public void CurrentLimit_AboveDeviceMaximum_IsClampedToDeviceMaximum()
    {
        var settings = new AppRuntimeSettings { TestVoltage = 220 };
        var ac = BuildModel(PowerSupplyType.Ac);
        ac.CurrentLimitA = 30;
        TestConfigurationValidator.Validate(ac, settings, Amend3a());
        ac.CurrentLimitA = 30.1;
        Assert.Equal(30, ac.EffectiveCurrentLimitA);
        Assert.Equal(30, SupplyPlanResolver.Default.ResolveSupplyPlan(
            ac, HardwareAvailability.RecipeOnly, 220).CurrentLimitA);
        TestConfigurationValidator.Validate(ac, settings, Amend3a());

        // 旧数据/配置包把交流默认 30 A 带到直流配方时，按直流设备最大值 20 A 收敛，不能阻断启动。
        var dc = BuildModel(PowerSupplyType.Dc);
        dc.CurrentLimitA = 30;
        Assert.Equal(20, dc.EffectiveCurrentLimitA);
        TestConfigurationValidator.Validate(dc, settings, Amend3a());
    }

    [Fact]
    public void TestConfigurationValidator_RejectsNegativeCurrentLimit()
    {
        var ac = BuildModel(PowerSupplyType.Ac);
        ac.CurrentLimitA = -1;
        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(ac, new AppRuntimeSettings { TestVoltage = 220 }, Amend3a()));
    }

    [Fact]
    public void TestConfigurationValidator_RejectsInvalidGlobalVoltageSettings()
    {
        var model = BuildModel(PowerSupplyType.Ac);
        var amend3a = Amend3a();
        var amend3b = Amend3b();

        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, new AppRuntimeSettings { TestVoltage = 0 }, amend3a, amend3b));
        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, new AppRuntimeSettings { VoltageDifferenceLimitV = -1 }, amend3a, amend3b));
        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, new AppRuntimeSettings { DcVoltageCompensation = double.NaN }, amend3a, amend3b));
        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, new AppRuntimeSettings { DcVoltageDecimalPlaces = 7 }, amend3a, amend3b));

        TestConfigurationValidator.Validate(model, new AppRuntimeSettings(), amend3a, amend3b);
    }

    private static VacuumModelSetting BuildModel(PowerSupplyType supplyType)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "LEGACY-VOLTAGE",
            PowerSupplyType = supplyType,
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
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

    private static CalibrationProfile Amend3a() => new() { ProfileKey = "Amend3a", StandardVoltage = 220 };
    private static CalibrationProfile Amend3b() => new() { ProfileKey = "Amend3b", StandardVoltage = 120 };

    private sealed class SequenceElectricMeter : IElectricMeter
    {
        private readonly ElectricReading[] _sequence;
        private readonly ElectricReading _fallback;
        private int _index;

        public SequenceElectricMeter(params ElectricReading[] sequence)
        {
            _sequence = sequence;
            _fallback = sequence.Length > 0 ? sequence[^1] : new ElectricReading(220, 3.45, 690, 50);
        }

        public bool IsConnected { get; private set; }
        public Task ConnectAsync(string portName, CancellationToken ct = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }
        public Task DisconnectAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            if (_index < _sequence.Length)
                return Task.FromResult<ElectricReading?>(_sequence[_index++]);
            return Task.FromResult<ElectricReading?>(_fallback);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
