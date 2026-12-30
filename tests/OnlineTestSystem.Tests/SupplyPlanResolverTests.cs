using ClosedXML.Excel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 供电方案统一解析的组合测试。
/// 覆盖验收标准要求的全部维度：
/// 交流/直流 × 电池产品/非电池产品 × 自动/继电器/程控模式 × 电源在线/离线 × AC电源启用/DC电源启用。
/// 并验证主界面、测试引擎、工艺卡、报告看到的是同一份供电方案。
/// </summary>
public class SupplyPlanResolverTests
{
    private static readonly SupplyPlanResolver Resolver = SupplyPlanResolver.Default;

    private static VacuumModelSetting Model(
        PowerSupplyType type,
        bool battery,
        double voltage = 220,
        double frequency = 50,
        double currentLimit = 0)
        => new()
        {
            ModelName = "C3003-B3",
            PowerSupplyType = type,
            IsBatteryProduct = battery,
            RotateVol = voltage,
            RatedFrequencyHz = frequency,
            CurrentLimitA = currentLimit,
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

        var plan = Resolver.ResolveSupplyPlan(model, hardware);

        // ① 生效供电类型：电池产品强制直流，其余取配方字段。
        var expectedType = battery ? PowerSupplyType.Dc : configuredType;
        Assert.Equal(expectedType, plan.SupplyType);
        Assert.Equal(configuredType, plan.ConfiguredSupplyType);
        Assert.Equal(battery, plan.IsBatteryProduct);

        // ② 模式
        Assert.Equal(mode, plan.Mode);

        // ③ 继电器模式：不占用程控电源，可用性与程控设备无关。
        if (mode == SupplyMode.Relay)
        {
            Assert.Null(plan.Device);
            Assert.False(plan.RequiresProgrammableDevice);
            Assert.True(plan.IsAvailable);
            Assert.Equal(SupplyPlanReasonCodes.RelayDirectSupply, plan.ReasonCode);
            Assert.Equal("Relay", plan.DeviceName);
            return;
        }

        // ④ 目标设备由生效供电类型唯一决定。
        var expectedDevice = expectedType == PowerSupplyType.Dc
            ? SupplyDeviceKind.DcPowerSupply
            : SupplyDeviceKind.AcPowerSource;
        Assert.Equal(expectedDevice, plan.Device);
        Assert.True(plan.RequiresProgrammableDevice);
        Assert.Equal(expectedType == PowerSupplyType.Dc ? "PSU" : "PA63000", plan.DeviceName);

        // ⑤ 可用性 = 所需设备「已启用」且「在线」；另一路的启用状态不影响结论。
        bool requiredEnabled = expectedType == PowerSupplyType.Dc ? dcEnabled : acEnabled;
        bool requiredOnline = expectedType == PowerSupplyType.Dc ? online : online;
        Assert.Equal(requiredEnabled && requiredOnline, plan.IsAvailable);
        Assert.Equal(requiredEnabled, plan.DeviceEnabled);
        Assert.Equal(requiredOnline, plan.DeviceOnline);

        // ⑥ 原因码必须说清是哪一环不满足。
        string expectedReason = !requiredEnabled
            ? (expectedType == PowerSupplyType.Dc
                ? SupplyPlanReasonCodes.DcSupplyDisabled
                : SupplyPlanReasonCodes.AcSourceDisabled)
            : !requiredOnline
                ? (expectedType == PowerSupplyType.Dc
                    ? SupplyPlanReasonCodes.DcSupplyOffline
                    : SupplyPlanReasonCodes.AcSourceOffline)
                : SupplyPlanReasonCodes.None;
        Assert.Equal(expectedReason, plan.ReasonCode);

        // ⑦ 直流供电不设频率；交流供电频率必须有效。
        if (expectedType == PowerSupplyType.Dc)
            Assert.Equal(0, plan.RatedFrequencyHz);
        else
            Assert.Equal(50, plan.RatedFrequencyHz);

        // ⑧ 配方字段与电池标记冲突时必须报出来（不能悄悄按交流执行）。
        Assert.Equal(battery && configuredType == PowerSupplyType.Ac, plan.HasConfigurationConflict);

        // ⑨ 电池产品 + 直流电源 = PSU 替代电池。
        Assert.Equal(battery && expectedType == PowerSupplyType.Dc, plan.IsBatterySubstitute);
    }

    [Fact]
    public void BatteryProduct_WithAcRecipe_UsesDcPlanAndDcCurrentLimit()
    {
        // 原始字段仍是交流，但生效口径必须是直流；限流也必须按直流取 20 A，
        // 否则会用 30 A 的交流限流去驱动 20 A 的直流电源。
        var model = Model(PowerSupplyType.Ac, battery: true);
        var hardware = new HardwareAvailability(SupplyMode.Programmable, true, true, true, true);

        var plan = Resolver.ResolveSupplyPlan(model, hardware);

        Assert.Equal(PowerSupplyType.Dc, plan.SupplyType);
        Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);
        Assert.Equal(20, plan.CurrentLimitA);
        Assert.Equal(20, model.EffectiveCurrentLimitA);
        Assert.True(plan.HasConfigurationConflict);
        Assert.True(plan.IsBatterySubstitute);
    }

    [Fact]
    public void NonBattery_AcRecipe_UsesAcPlanAndAcCurrentLimit()
    {
        var model = Model(PowerSupplyType.Ac, battery: false);
        var hardware = new HardwareAvailability(SupplyMode.Programmable, true, true, true, true);

        var plan = Resolver.ResolveSupplyPlan(model, hardware);

        Assert.Equal(PowerSupplyType.Ac, plan.SupplyType);
        Assert.Equal(SupplyDeviceKind.AcPowerSource, plan.Device);
        Assert.Equal(30, plan.CurrentLimitA);
        Assert.Equal(30, model.EffectiveCurrentLimitA);
        Assert.False(plan.HasConfigurationConflict);
    }

    [Fact]
    public void ExplicitCurrentLimit_Wins_OverTypeDefault()
    {
        var model = Model(PowerSupplyType.Dc, battery: false, currentLimit: 12);
        var plan = Resolver.ResolveSupplyPlan(model, HardwareAvailability.RecipeOnly);

        Assert.Equal(12, plan.CurrentLimitA);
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
    public void RelayMode_SkipsCalibrationRecipeVoltage_UsesMeasuredVoltage()
    {
        // 继电器直供没有程控设定值：标定档只能按稳定后的实测电压选。
        var model = Model(PowerSupplyType.Ac, battery: false);
        var plan = Resolver.ResolveSupplyPlan(model, new HardwareAvailability(SupplyMode.Relay));

        Assert.Equal(CalibrationSupplyMode.External, CalibrationProfileResolver.SupplyModeOf(plan));
    }

    [Fact]
    public void ProgrammableMode_CalibrationFollowsEffectiveSupplyType()
    {
        var batteryPlan = Resolver.ResolveSupplyPlan(
            Model(PowerSupplyType.Ac, battery: true),
            new HardwareAvailability(SupplyMode.Programmable, true, true, true, true));
        Assert.Equal(CalibrationSupplyMode.ProgrammableDc, CalibrationProfileResolver.SupplyModeOf(batteryPlan));

        var acPlan = Resolver.ResolveSupplyPlan(
            Model(PowerSupplyType.Ac, battery: false),
            new HardwareAvailability(SupplyMode.Programmable, true, true, true, true));
        Assert.Equal(CalibrationSupplyMode.ProgrammableAc, CalibrationProfileResolver.SupplyModeOf(acPlan));
    }

    [Fact]
    public async Task Engine_BatteryProductWithAcRecipe_PowersViaDsuSupply()
    {
        // 引擎必须按统一方案上电：配方原始字段写交流，电池产品实际走直流电源。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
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

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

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
        // 走的是直流电源：交流变频电源不能被上电。
        Assert.Equal(21.6, hw.MockState.PowerSupplyVoltageSetpoint);
        Assert.False(hw.MockState.AcOutputOn);
        Assert.False(hw.MockState.PowerSupplyOutputOn);
    }

    [Fact]
    public async Task Engine_SnapshotAndReport_MatchTheResolvedPlan()
    {
        // 同一个配置在引擎、快照与报告里必须是同一份供电方案。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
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

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var plan = engine.CurrentSupplyPlan;
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);

        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        Assert.Equal(plan.SupplyType.ToString(), snapshot!.Supply.SupplyType);
        Assert.Equal(plan.DeviceName, snapshot.Supply.Device);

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
        var plan = Resolver.ResolveSupplyPlan(model, HardwareAvailability.RecipeOnly);

        string path = Path.Combine(Path.GetTempPath(), $"craft-{Guid.NewGuid():N}.xlsx");
        try
        {
            new RecipeCraftCardGenerator().GenerateExcel(model, CraftTexts(), path);

            using var workbook = new XLWorkbook(path);
            var sheet = workbook.Worksheet("CraftCard");
            string supplyLine = sheet.Cell(3, 5).GetString();

            Assert.Equal(SupplyDeviceKind.DcPowerSupply, plan.Device);
            Assert.Contains("PSU", supplyLine);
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
