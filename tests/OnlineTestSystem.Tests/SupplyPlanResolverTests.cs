using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 供电方案统一解析的组合测试：
/// 交流 → HEC-1110 变频电源（需启用且在线）；直流 → PSU（需启用且在线）；
/// 电池产品强制直流；全局试验电压由调用方传入。
/// </summary>
public class SupplyPlanResolverTests
{
    private static readonly SupplyPlanResolver Resolver = SupplyPlanResolver.Default;

    private static VacuumModelSetting Model(
        PowerSupplyType type,
        bool battery,
        double voltage = 220,
        double frequency = 50)
        => new()
        {
            ModelName = "C3003-B3",
            PowerSupplyType = type,
            IsBatteryProduct = battery,
            RotateVol = voltage,
            RatedFrequencyHz = frequency,
            OpenHosize = 50
        };

    /// <summary>全部组合：2(类型) × 2(电池) × 3(模式) × 2(AC启用) × 2(DC启用) × 2(在线)。</summary>
    public static IEnumerable<object[]> Matrix()
    {
        foreach (var type in new[] { PowerSupplyType.Ac, PowerSupplyType.Dc })
        foreach (var battery in new[] { false, true })
        foreach (var mode in new[] { SupplyMode.Automatic, SupplyMode.Relay, SupplyMode.Programmable })
        foreach (var acEnabled in new[] { false, true })
        foreach (var dcEnabled in new[] { false, true })
        foreach (var online in new[] { false, true })
        {
            yield return new object[] { type, battery, mode, acEnabled, dcEnabled, online };
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void ResolveSupplyPlan_AllCombinations_AreConsistent(
        PowerSupplyType configuredType,
        bool battery,
        SupplyMode mode,
        bool acEnabled,
        bool dcEnabled,
        bool online)
    {
        var model = Model(configuredType, battery);
        var hardware = new HardwareAvailability(mode, acEnabled, online, dcEnabled, online);
        const double testVoltage = 220;

        var plan = Resolver.ResolveSupplyPlan(model, hardware, testVoltage);

        // ① 生效供电类型：电池产品强制直流，其余取配方字段。
        var expectedType = battery ? PowerSupplyType.Dc : configuredType;
        Assert.Equal(expectedType, plan.SupplyType);
        Assert.Equal(configuredType, plan.ConfiguredSupplyType);
        Assert.Equal(battery, plan.IsBatteryProduct);
        Assert.Equal(testVoltage, plan.TestVoltage);

        // ② 冲突必须如实上报。
        Assert.Equal(battery && configuredType == PowerSupplyType.Ac, plan.HasConfigurationConflict);

        // ③ 交流：HEC-1110 程控，可用性只看交流电源是否启用且在线。
        if (expectedType == PowerSupplyType.Ac)
        {
            Assert.Equal(SupplyMode.Programmable, plan.Mode);
            Assert.Equal(SupplyDeviceKind.AcPowerSource, plan.Device);
            Assert.True(plan.RequiresProgrammableDevice);
            Assert.Equal("HEC-1110", plan.DeviceName);
            Assert.Equal(acEnabled, plan.DeviceEnabled);
            Assert.Equal(online, plan.DeviceOnline);
            Assert.Equal(acEnabled && online, plan.IsAvailable);

            string expectedAcReason = !acEnabled
                ? SupplyPlanReasonCodes.AcSourceDisabled
                : !online
                    ? SupplyPlanReasonCodes.AcSourceOffline
                    : SupplyPlanReasonCodes.None;
            Assert.Equal(expectedAcReason, plan.ReasonCode);
            Assert.Equal(50, plan.RatedFrequencyHz);
            Assert.False(plan.IsBatterySubstitute);
            return;
        }

        // ④ 直流：PSU 程控，可用性只看 DC 电源是否启用且在线。
        Assert.Equal(SupplyMode.Programmable, plan.Mode);
        Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);
        Assert.True(plan.RequiresProgrammableDevice);
        Assert.Equal("PSU", plan.DeviceName);
        Assert.Equal(dcEnabled, plan.DeviceEnabled);
        Assert.Equal(online, plan.DeviceOnline);
        Assert.Equal(dcEnabled && online, plan.IsAvailable);

        string expectedReason = !dcEnabled
            ? SupplyPlanReasonCodes.DcSupplyDisabled
            : !online
                ? SupplyPlanReasonCodes.DcSupplyOffline
                : SupplyPlanReasonCodes.None;
        Assert.Equal(expectedReason, plan.ReasonCode);

        // ⑤ 直流供电不设频率。
        Assert.Equal(0, plan.RatedFrequencyHz);

        // ⑥ 电池产品 + 直流电源 = PSU 替代电池。
        Assert.Equal(battery, plan.IsBatterySubstitute);
    }

    [Fact]
    public void InvalidGlobalTestVoltage_IsUnavailable()
    {
        var hardware = new HardwareAvailability(SupplyMode.Programmable, true, true, true, true);
        var acPlan = Resolver.ResolveSupplyPlan(Model(PowerSupplyType.Ac, battery: false), hardware, 0);
        var dcPlan = Resolver.ResolveSupplyPlan(Model(PowerSupplyType.Dc, battery: false), hardware, -1);

        Assert.False(acPlan.IsAvailable);
        Assert.Equal(SupplyPlanReasonCodes.InvalidConfiguration, acPlan.ReasonCode);
        Assert.False(dcPlan.IsAvailable);
        Assert.Equal(SupplyPlanReasonCodes.InvalidConfiguration, dcPlan.ReasonCode);
    }

    [Fact]
    public void BatteryProduct_WithAcRecipe_UsesDcPlan()
    {
        // 原始字段仍是交流，但生效口径必须是直流；冲突与替代电池标记必须如实上报。
        var model = Model(PowerSupplyType.Ac, battery: true);
        var hardware = new HardwareAvailability(SupplyMode.Programmable, true, true, true, true);

        var plan = Resolver.ResolveSupplyPlan(model, hardware, 24);

        Assert.Equal(PowerSupplyType.Dc, plan.SupplyType);
        Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);
        Assert.True(plan.HasConfigurationConflict);
        Assert.True(plan.IsBatterySubstitute);
        Assert.Equal(24, plan.TestVoltage);
    }

    [Fact]
    public void NonBattery_AcRecipe_UsesHec1110Plan()
    {
        var model = Model(PowerSupplyType.Ac, battery: false);
        var hardware = new HardwareAvailability(SupplyMode.Programmable, true, true, true, true);

        var plan = Resolver.ResolveSupplyPlan(model, hardware, 220);

        Assert.Equal(PowerSupplyType.Ac, plan.SupplyType);
        Assert.Equal(SupplyDeviceKind.AcPowerSource, plan.Device);
        Assert.Equal(SupplyMode.Programmable, plan.Mode);
        Assert.True(plan.IsAvailable);
        Assert.False(plan.HasConfigurationConflict);
    }

    [Theory]
    [InlineData(true, true, SupplyMode.Programmable)]
    [InlineData(true, false, SupplyMode.Automatic)]
    [InlineData(false, true, SupplyMode.Automatic)]
    [InlineData(false, false, SupplyMode.Relay)]
    public void BenchModeOf_DerivesModeFromEnabledSupplies(bool acEnabled, bool dcEnabled, SupplyMode expected)
    {
        var settings = new AppRuntimeSettings { EnableAcPowerSource = acEnabled, EnablePowerSupply = dcEnabled };

        Assert.Equal(expected, SupplyPlanResolver.BenchModeOf(settings));
    }

    [Fact]
    public async Task Engine_BatteryProductWithAcRecipe_PowersViaDsuSupply()
    {
        // 引擎必须按统一方案上电：配方原始字段写交流，电池产品实际走直流电源。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, TestVoltage = 21.6 };
        var model = new VacuumModelSetting
        {
            ModelName = "BAT-01",
            QTime = 1,
            OpenHosize = 50,
            RotateVol = 21.6,
            NgTime = 1,
            PowerSupplyType = PowerSupplyType.Ac,
            IsBatteryProduct = true,
            EnableOpenTest = true,
            EnableVacTest = false,
            LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, settings.TestVoltage);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var logs = new List<string>();
        engine.LogMessage += m => logs.Add(m);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var plan = engine.CurrentSupplyPlan;
        Assert.Equal(PowerSupplyType.Dc, plan.SupplyType);
        Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(21.6, 3.45, 74.5, 0),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.True(record is not null, string.Join(Environment.NewLine, logs));
        // 走的是直流电源：交流变频电源不能被上电，直流继电器在测试期间吸合、结束后断开。
        Assert.Equal(21.6, hw.MockState.PowerSupplyVoltageSetpoint);
        Assert.False(hw.MockState.AcOutputOn);
        Assert.False(hw.MockState.PowerSupplyOutputOn);
        Assert.False(hw.MockState.IsOutputOn(hw.MockState.IoMap.DcSupply));
    }

    [Fact]
    public async Task Engine_SnapshotAndReport_MatchTheResolvedPlan()
    {
        // 同一个配置在引擎、快照与报告里必须是同一份供电方案。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, TestVoltage = 220 };
        var model = new VacuumModelSetting
        {
            ModelName = "AC-01",
            QTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            NgTime = 1,
            PowerSupplyType = PowerSupplyType.Ac,
            EnableOpenTest = true,
            EnableVacTest = false,
            LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, settings.TestVoltage);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var plan = engine.CurrentSupplyPlan;
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(220, hw.MockState.RatedVoltage);

        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        Assert.Equal(plan.SupplyType.ToString(), snapshot!.Supply.SupplyType);
        Assert.Equal(plan.DeviceName, snapshot.Supply.Device);
        Assert.Equal(220, snapshot.TestVoltage);

        var data = new TestReportDataBuilder().Build(record, ReportTexts.Default);
        Assert.NotNull(data.SupplySummary);
        Assert.Contains(plan.DeviceName, data.SupplySummary);
        Assert.Contains("AC", data.SupplySummary);
    }

    [Fact]
    public void RecipeCraftCard_UsesTheSameDeviceAsThePlan()
    {
        // 工艺卡是现场照着接线的依据：必须与引擎/界面显示同一台设备。
        var model = Model(PowerSupplyType.Ac, battery: true);
        var plan = Resolver.ResolveSupplyPlan(model, HardwareAvailability.RecipeOnly, 220);

        string path = Path.Combine(Path.GetTempPath(), $"craft-{Guid.NewGuid():N}.xlsx");
        try
        {
            new RecipeCraftCardGenerator().GenerateExcel(model, CraftTexts(), path, testVoltage: 220);

            using var workbook = new XLWorkbook(path);
            var sheet = workbook.Worksheet("CraftCard");
            string supplyLine = sheet.Cell(3, 5).GetString();

            Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);
            Assert.Contains("PSU", supplyLine);
            Assert.DoesNotContain("HEC-1110", supplyLine);
            Assert.DoesNotContain("PA63000", supplyLine);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static RecipeCraftCardTexts CraftTexts() => new(
        Title: "工艺卡",
        Model: "机种",
        Line: "线体",
        Voltage: "电压",
        FlowUnit: "风量单位",
        Step: "步骤",
        Enabled: "启用",
        Time: "时间",
        Hole: "孔径",
        Limits: "限值",
        Caliber: "口径",
        LabelSize: "标签尺寸",
        ExportedAt: "导出时间",
        Yes: "是",
        No: "否",
        StepLabels: new Dictionary<string, string>(),
        ItemLabels: new Dictionary<string, string>());
}
