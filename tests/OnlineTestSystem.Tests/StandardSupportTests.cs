using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Mock;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 国标 / 欧标 / 美标支持：标准目录、单位换算、程控电源接入、闭环容差与记录/报告留痕。
/// </summary>
public class StandardSupportTests
{
    // ── 标准目录与换算 ──────────────────────────────────────────────────

    [Fact]
    public void Catalog_DefinesExpectedDefaultsForCnEuUs()
    {
        var cn = TestStandardCatalog.Get(TestStandard.CN);
        Assert.Equal(220, cn.DefaultVoltage);
        Assert.Equal(50, cn.DefaultFrequencyHz);
        Assert.Equal(FlowUnit.LiterPerSecond, cn.DefaultFlowUnit);
        Assert.Equal(PressureUnit.KPa, cn.VacuumUnit);

        var eu = TestStandardCatalog.Get(TestStandard.EU);
        Assert.Equal(230, eu.DefaultVoltage);
        Assert.Equal(50, eu.DefaultFrequencyHz);
        Assert.Equal(FlowUnit.LiterPerSecond, eu.DefaultFlowUnit);
        Assert.Equal("EN 60312-1 / EN IEC 62885-2", eu.MethodName);

        var us = TestStandardCatalog.Get(TestStandard.US);
        Assert.Equal(120, us.DefaultVoltage);
        Assert.Equal(60, us.DefaultFrequencyHz);
        Assert.Equal(FlowUnit.Cfm, us.DefaultFlowUnit);
        Assert.Equal(PressureUnit.InH2O, us.VacuumUnit);
        Assert.Equal("ASTM F558", us.MethodName);
    }

    [Fact]
    public void FlowUnitConverter_RoundTripsAndMatchesAstmFormula()
    {
        Assert.Equal(0.06, FlowUnitConverter.Convert(1, FlowUnit.LiterPerSecond, FlowUnit.CubicMeterPerMinute), 6);
        Assert.Equal(1, FlowUnitConverter.Convert(0.06, FlowUnit.CubicMeterPerMinute, FlowUnit.LiterPerSecond), 6);

        double cfm = FlowUnitConverter.Convert(1, FlowUnit.LiterPerSecond, FlowUnit.Cfm);
        Assert.Equal(2.11888, cfm, 4);
        Assert.Equal(1, FlowUnitConverter.Convert(cfm, FlowUnit.Cfm, FlowUnit.LiterPerSecond), 6);

        // 1 kPa = 4.01463 inH2O
        Assert.Equal(4.01463, FlowUnitConverter.VacuumFromKpa(1, PressureUnit.InH2O), 4);
        Assert.Equal(1, FlowUnitConverter.VacuumFromKpa(1, PressureUnit.KPa), 6);

        // ASTM F558：Air Watts = CFM × inH2O ÷ 8.5
        Assert.Equal(10, FlowUnitConverter.AirWatts(85, 1), 6);
    }

    [Fact]
    public void JsonRoundTrip_PreservesCfmAndLegacyFlowUnit()
    {
        var cfm = new VacuumModelSetting
        {
            Standard = TestStandard.US,
            FlowUnit = FlowUnit.Cfm,
            RotateVol = 120,
            RatedFrequencyHz = 60
        };

        string json = JsonSerializer.Serialize(cfm);
        var back = JsonSerializer.Deserialize<VacuumModelSetting>(json)!;

        Assert.Equal(FlowUnit.Cfm, back.FlowUnit);
        Assert.True(back.UnitIsCfm);
        Assert.False(back.UnitIsLiterPerSec);

        // 老配置包只有 UnitIsLiterPerSec=false：仍应解释为 m³/min
        var legacy = new VacuumModelSetting { UnitIsLiterPerSec = false };
        Assert.Equal(FlowUnit.CubicMeterPerMinute, legacy.FlowUnit);
        Assert.False(legacy.UnitIsCfm);

        var legacyJson = "{\"ModelName\":\"OLD\",\"UnitIsLiterPerSec\":false}";
        var legacyBack = JsonSerializer.Deserialize<VacuumModelSetting>(legacyJson)!;
        Assert.Equal(FlowUnit.CubicMeterPerMinute, legacyBack.FlowUnit);
    }

    [Fact]
    public void CopyValuesFrom_CopiesStandardAndSupplyFields()
    {
        var source = new VacuumModelSetting
        {
            Standard = TestStandard.US,
            FlowUnit = FlowUnit.Cfm,
            RatedFrequencyHz = 60,
            VoltageTolerancePct = 1.5,
            FrequencyTolerancePct = 0.5,
            CurrentLimitA = 12,
            SupplyMode = SupplyMode.Programmable
        };
        var target = new VacuumModelSetting();

        target.CopyValuesFrom(source);

        Assert.Equal(TestStandard.US, target.Standard);
        Assert.Equal(FlowUnit.Cfm, target.FlowUnit);
        Assert.Equal(60, target.RatedFrequencyHz);
        Assert.Equal(1.5, target.VoltageTolerancePct);
        Assert.Equal(0.5, target.FrequencyTolerancePct);
        Assert.Equal(12, target.CurrentLimitA);
        Assert.Equal(SupplyMode.Programmable, target.SupplyMode);
        Assert.False(target.UnitIsLiterPerSec);
    }

    [Fact]
    public void Model_VoltageRangeDerivesTestVoltage_AndBatteryForcesDc()
    {
        var model = new VacuumModelSetting
        {
            RotateVol = 220,
            RatedVoltageMin = 220,
            RatedVoltageMax = 240,
            IsBatteryProduct = true,
            PowerSupplyType = PowerSupplyType.Ac
        };

        Assert.True(model.HasRatedVoltageRange);
        Assert.Equal(230, model.EffectiveTestVoltage);
        Assert.Equal(PowerSupplyType.Dc, model.EffectivePowerSupplyType);
        model.SyncTestVoltageFromRange();
        Assert.Equal(230, model.RotateVol);

        // 未配置范围：保持单值额定电压与配置的供电类型
        var single = new VacuumModelSetting { RotateVol = 120 };
        Assert.False(single.HasRatedVoltageRange);
        Assert.Equal(120, single.EffectiveTestVoltage);
        Assert.Equal(PowerSupplyType.Ac, single.EffectivePowerSupplyType);

        // 上下限倒挂不算有效范围
        var invalid = new VacuumModelSetting { RatedVoltageMin = 240, RatedVoltageMax = 220, RotateVol = 220 };
        Assert.False(invalid.HasRatedVoltageRange);
        Assert.Equal(220, invalid.EffectiveTestVoltage);
    }

    [Fact]
    public void CopyValuesFrom_CopiesBatteryAndVoltageRangeAndDerivesTestVoltage()
    {
        var source = new VacuumModelSetting
        {
            RatedVoltageMin = 220,
            RatedVoltageMax = 240,
            RotateVol = 220,
            IsBatteryProduct = true,
            DeclaredValuesParticipateInJudgement = true,
            PowerSupplyType = PowerSupplyType.Ac
        };
        var target = new VacuumModelSetting();

        target.CopyValuesFrom(source);

        Assert.True(target.IsBatteryProduct);
        Assert.Equal(220, target.RatedVoltageMin);
        Assert.Equal(240, target.RatedVoltageMax);
        Assert.Equal(230, target.RotateVol);
        Assert.True(target.DeclaredValuesParticipateInJudgement);
    }

    [Fact]
    public void SpecSnapshot_FreezesBatteryVoltageRangeAndDeclaredJudgement()
    {
        var model = new VacuumModelSetting
        {
            Standard = TestStandard.EU,
            RotateVol = 220,
            RatedVoltageMin = 220,
            RatedVoltageMax = 240,
            IsBatteryProduct = true,
            DeclaredInputPowerW = 650,
            DeclaredValuesParticipateInJudgement = true
        };
        var snap = SpecSnapshot.From(model, new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3));

        Assert.True(snap.IsBatteryProduct);
        Assert.Equal(220, snap.RatedVoltageMin);
        Assert.Equal(240, snap.RatedVoltageMax);
        Assert.Equal(230, snap.TestVoltage);
        Assert.True(snap.DeclaredValuesParticipateInJudgement);

        // 老记录缺字段：按未配置/未开启解释
        var legacy = SpecSnapshot.TryParse("{}")!;
        Assert.Null(legacy.IsBatteryProduct);
        Assert.Null(legacy.DeclaredValuesParticipateInJudgement);
        Assert.Null(legacy.RatedVoltageMin);
        Assert.Null(legacy.RatedVoltageMax);
    }

    [Fact]
    public void SpecSnapshot_FreezesStandardAndSupplyAndKeepsLegacyKeysStable()
    {
        var legacy = SpecSnapshot.TryParse("{}")!;
        Assert.Equal("CN", legacy.StandardKey);
        Assert.Equal(string.Empty, legacy.FlowUnitKey);

        var cnModel = new VacuumModelSetting { Standard = TestStandard.CN, FlowUnit = FlowUnit.LiterPerSecond };
        var cnSnap = SpecSnapshot.From(cnModel, new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3));
        // 国标默认单位与老记录同组，不拆散历史 Cpk
        Assert.Equal(legacy.FlowUnitKey, cnSnap.FlowUnitKey);
        Assert.Equal("CN", cnSnap.StandardKey);

        var usModel = new VacuumModelSetting { Standard = TestStandard.US, FlowUnit = FlowUnit.Cfm, RotateVol = 120, RatedFrequencyHz = 60 };
        var usSnap = SpecSnapshot.From(usModel, new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3));
        Assert.Equal("US", usSnap.StandardKey);
        Assert.Equal("CFM", usSnap.FlowUnitKey);
        Assert.Equal(60, usSnap.RatedFrequencyHz);
        Assert.Equal(PressureUnit.InH2O, usSnap.VacuumUnit);
    }

    // ── 程控电源接入主流程 ──────────────────────────────────────────────

    [Fact]
    public async Task Engine_UsRecipe_ProgrammableAcSupply_Runs60Hz120VAndRecordsAirWatts()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildWideModel(
            standard: TestStandard.US,
            voltage: 120,
            frequency: 60,
            flowUnit: FlowUnit.Cfm,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Programmable,
            enableEta1: true);

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(120));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(120, 3.45, 690, 60),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("US", record.Standard);
        Assert.Equal("CFM", record.Unit);
        Assert.True(record.TestQ > 0);
        Assert.True(record.ExportAirWatts > 0, "ASTM F558 air watts must be recorded");
        // 真空度按美标 inH2O 记录（若仍按 kPa 存，数值会只有 1/4 左右）
        Assert.True(record.TestVacuum > 15, $"vacuum should be in inH2O, got {record.TestVacuum}");

        // 程控电源设定值：120 V / 60 Hz，并在测试结束时确认关闭
        Assert.Equal(120, hw.MockState.AcVoltageSetpoint);
        Assert.Equal(60, hw.MockState.AcFrequencySetpoint);
        Assert.False(hw.MockState.AcOutputOn);

        var spec = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(spec);
        Assert.Equal("US", spec!.Standard);
        Assert.Equal("CFM", spec.FlowUnit);
        Assert.NotNull(spec.Supply);
        Assert.Equal("Programmable", spec.Supply!.Mode);
        Assert.Equal("PA63000", spec.Supply.Device);
        Assert.Equal(120, spec.Supply.SetVoltage);
        Assert.Equal(60, spec.Supply.SetFrequencyHz);
        Assert.True(spec.Supply.WithinTolerance);

        // 报告口径：CFM / inH2O / Air Watts
        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.Equal("US", report.Standard);
        Assert.Equal("ASTM F558", report.StandardMethod);
        Assert.Contains("PA63000", report.SupplySummary);
        Assert.Contains(report.Rows, r => r.Key == "Q" && r.Unit == "CFM");
        Assert.Contains(report.Rows, r => r.Key == "Vacuum" && r.Unit == "inH2O");
        Assert.Contains(report.Rows, r => r.Key == "AirWatts" && r.Unit == "AW");
    }

    [Fact]
    public async Task Engine_DcRecipe_ProgrammablePsu_DoesNotApplyLegacySeriesMultiplier()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnablePowerSupply = true };
        var model = BuildWideModel(
            standard: TestStandard.CN,
            voltage: 24,
            frequency: 50,
            flowUnit: FlowUnit.CubicMeterPerMinute,
            supplyType: PowerSupplyType.Dc,
            supplyMode: SupplyMode.Programmable,
            enableEta1: false);
        model.DcVoltageThreshold = 60;
        model.DcSeriesMultiplier = 2;

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(24));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(24, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("m³/min", record.Unit);
        // PSU 直供 24V 时不得再乘旧工位的串联系数（否则功率会翻倍到 ~1380W）
        Assert.InRange(record.TestOpenPower, 300, 1000);
        Assert.Equal(24, hw.MockState.PowerSupplyVoltageSetpoint);
        Assert.False(hw.MockState.PowerSupplyOutputOn);

        var spec = SpecSnapshot.TryParse(record.SpecSnapshotJson)!;
        Assert.Equal("PSU", spec.Supply!.Device);
        Assert.Equal(24, spec.Supply.SetVoltage);
        Assert.True(spec.Supply.WithinTolerance);
    }

    [Fact]
    public async Task Engine_ProgrammableMode_WithoutConnectedSupply_AbortsInsteadOfSilentFallback()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = false };
        var model = BuildWideModel(
            standard: TestStandard.EU,
            voltage: 230,
            frequency: 50,
            flowUnit: FlowUnit.LiterPerSecond,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Programmable);

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(120));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(230, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.False(hw.MockState.IsOutputOn(1));
        Assert.False(hw.MockState.IsOutputOn(2));
        Assert.True(engine.CurrentSnapshot.Phase is TestPhase.Failed or TestPhase.Unsafe);
    }

    [Fact]
    public async Task Engine_ProgrammableAcSupply_OutOfVoltageTolerance_AbortsTest()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildWideModel(
            standard: TestStandard.EU,
            voltage: 230,
            frequency: 50,
            flowUnit: FlowUnit.LiterPerSecond,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Programmable);
        model.VoltageTolerancePct = 1.0;

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 回读电压偏离设定值 2%：超出 ±1% 容差，必须在开测阶段中止
        var drifting = new VoltageDriftAcSource(hw.AcPowerSource, factor: 1.02);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, drifting);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(120));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(230, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.False(hw.MockState.AcOutputOn);
        Assert.True(engine.CurrentSnapshot.Phase is TestPhase.Failed or TestPhase.Unsafe);
    }

    [Fact]
    public async Task Engine_UsRecipe_RelayMode_StillRecordsStandardAndReportUnits()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildWideModel(
            standard: TestStandard.US,
            voltage: 120,
            frequency: 60,
            flowUnit: FlowUnit.Cfm,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Auto);

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(120));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(120, 3.45, 690, 60),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("US", record.Standard);
        Assert.Equal("CFM", record.Unit);
        Assert.False(hw.MockState.IsOutputOn(1));
        Assert.False(hw.MockState.IsOutputOn(2));

        var spec = SpecSnapshot.TryParse(record.SpecSnapshotJson)!;
        Assert.Equal("Relay", spec.Supply!.Mode);
        Assert.Equal("IO", spec.Supply.Device);
        Assert.Null(spec.Supply.WithinTolerance);

        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.Contains(report.Rows, r => r.Key == "Q" && r.Unit == "CFM");
        Assert.Contains(report.Rows, r => r.Key == "Vacuum" && r.Unit == "inH2O");
    }

    [Fact]
    public async Task Engine_ProgrammableMode_StartsOnRequestWithoutPrePowerCurrent()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnableAcPowerSource = true };
        var model = BuildWideModel(
            standard: TestStandard.EU,
            voltage: 230,
            frequency: 50,
            flowUnit: FlowUnit.LiterPerSecond,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Programmable);

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        // 程控模式下开测前产品不带电（无电流），不能靠 0.4A 自动触发
        hw.MockState.CleanerPoweredOn = false;

        var completed = new TaskCompletionSource<TestRecord?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(120));
        engine.TestCompletedAsync += record =>
        {
            completed.TrySetResult(record);
            return Task.CompletedTask;
        };
        engine.StartMonitor();
        try
        {
            await Task.Delay(600);
            Assert.False(completed.Task.IsCompleted, "idle programmable mode must wait for an explicit start");

            engine.RequestStart();
            var record = await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.NotNull(record);
            Assert.Equal("EU", record!.Standard);
            Assert.Equal(230, hw.MockState.AcVoltageSetpoint);
            Assert.Equal(50, hw.MockState.AcFrequencySetpoint);
            Assert.False(hw.MockState.AcOutputOn);
            Assert.True(SpecSnapshot.TryParse(record.SpecSnapshotJson)!.Supply!.WithinTolerance);
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task Engine_BatteryProduct_WithPsu_DerivesTestVoltageAndMarksBatterySubstitute()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, EnablePowerSupply = true };
        // 配方仍写交流：电池产品必须按直流口径走 PSU，而不是按配置误接交流电源
        var model = BuildWideModel(
            standard: TestStandard.CN,
            voltage: 24,
            frequency: 50,
            flowUnit: FlowUnit.CubicMeterPerMinute,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Programmable,
            enableEta1: false);
        model.IsBatteryProduct = true;
        model.RatedVoltageMin = 21.6;
        model.RatedVoltageMax = 26.4; // 中值 24 V 作为试验电压

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(24));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(24, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(24, hw.MockState.PowerSupplyVoltageSetpoint);
        Assert.False(hw.MockState.AcOutputOn);

        var spec = SpecSnapshot.TryParse(record!.SpecSnapshotJson)!;
        Assert.True(spec.IsBatteryProduct);
        Assert.Equal(21.6, spec.RatedVoltageMin);
        Assert.Equal(26.4, spec.RatedVoltageMax);
        Assert.Equal(24, spec.TestVoltage);
        Assert.Equal("PSU", spec.Supply!.Device);
        Assert.True(spec.Supply.BatterySubstitute);

        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.True(report.IsBatteryProduct);
        Assert.Equal(21.6, report.RatedVoltageMin);
        Assert.Equal(26.4, report.RatedVoltageMax);
        Assert.Equal(24, report.TestVoltage);
        Assert.Contains("PSU battery substitute", report.SupplySummary);
    }

    [Fact]
    public async Task Engine_DeclaredValuesParticipateInJudgement_MarksNgWhenOutOfTolerance()
    {
        var (record, spec) = await RunDeclaredJudgementAsync(participate: true);

        Assert.NotNull(record);
        Assert.Equal("NG", record!.TestValue);
        Assert.True(spec!.DeclaredValuesParticipateInJudgement);

        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.True(report.DeclaredInJudgement);
        Assert.False(report.DeclaredWithinTolerance);
        Assert.Contains(report.NgItems, x => x.Contains("Input power"));
    }

    [Fact]
    public async Task Engine_DeclaredValues_ReportOnlyWhenSwitchOff()
    {
        var (record, spec) = await RunDeclaredJudgementAsync(participate: false);

        Assert.NotNull(record);
        Assert.Equal("OK", record!.TestValue);
        Assert.False(spec!.DeclaredValuesParticipateInJudgement);

        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.False(report.DeclaredInJudgement);
        Assert.False(report.DeclaredWithinTolerance);
        Assert.Empty(report.NgItems);
    }

    [Fact]
    public void Report_ShowsBatteryVoltageRangeAndDeclaredJudgement()
    {
        var model = new VacuumModelSetting
        {
            Standard = TestStandard.EU,
            RotateVol = 220,
            RatedVoltageMin = 220,
            RatedVoltageMax = 240,
            IsBatteryProduct = true,
            DeclaredInputPowerW = 500,
            DeclaredVerificationTolerancePct = 10,
            DeclaredValuesParticipateInJudgement = true
        };
        var snap = SpecSnapshot.From(model, new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3));
        snap.Supply = new SupplySnapshot
        {
            Mode = "Programmable",
            Device = "PSU",
            SetVoltage = 230,
            WithinTolerance = true,
            BatterySubstitute = true
        };
        var record = new TestRecord
        {
            RecId = "R-BAT",
            ModelName = "M-BAT",
            Standard = "EU",
            Unit = "L/s",
            TestOpenPower = 700,
            TestValue = "NG",
            SpecSnapshotJson = snap.ToJson()
        };

        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.True(report.IsBatteryProduct);
        Assert.Equal(220, report.RatedVoltageMin);
        Assert.Equal(240, report.RatedVoltageMax);
        Assert.Equal(230, report.TestVoltage);
        Assert.True(report.DeclaredInJudgement);
        Assert.Contains("PSU battery substitute", report.SupplySummary);
        Assert.Contains(report.NgItems, x => x.Contains("Input power"));

        var localized = new TestReportDataBuilder().Build(
            record, null, ReportTexts.Default with { SupplyBatterySubstitute = "PSU 替代电池" });
        Assert.Contains("PSU 替代电池", localized.SupplySummary);
    }

    [Fact]
    public void Report_DeclaredValuesVerification_ComparesMeasuredAgainstDeclaredAndTolerance()
    {
        var model = new VacuumModelSetting
        {
            Standard = TestStandard.EU,
            DeclaredInputPowerW = 650,
            DeclaredSuctionPowerW = 400,
            DeclaredEfficiencyPct = 30,
            DeclaredVerificationTolerancePct = 10
        };
        var snap = SpecSnapshot.From(model, new CalibrationProfile(), new EnvironmentReading(20, 60, 101.3));
        var record = new TestRecord
        {
            RecId = "R-DECL",
            ModelName = "M-DECL",
            Standard = "EU",
            Unit = "L/s",
            TestOpenPower = 700,
            ExportP = 380,
            ExportEta = "25",
            TestValue = "OK",
            SpecSnapshotJson = snap.ToJson()
        };

        var report = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);

        Assert.True(report.HasDeclaredValues);
        Assert.Equal(3, report.DeclaredRows!.Count);
        Assert.True(report.DeclaredRows.Single(r => r.Key == "DeclaredInputPower").Passed);   // 700 ≤ 715
        Assert.True(report.DeclaredRows.Single(r => r.Key == "DeclaredSuctionPower").Passed); // 380 ≥ 360
        Assert.False(report.DeclaredRows.Single(r => r.Key == "DeclaredEfficiency").Passed);  // 25 < 27
        Assert.False(report.DeclaredWithinTolerance);
    }

    [Fact]
    public void Report_SupplySummary_UsesLocalizedTexts()
    {
        var snap = new SpecSnapshot
        {
            ModelName = "M-SUP",
            Supply = new SupplySnapshot
            {
                Mode = "Programmable",
                Device = "PA63000",
                SetVoltage = 230,
                SetFrequencyHz = 50,
                SetCurrentLimitA = 10,
                MaxVoltageDeviationPct = 0.4,
                MaxFrequencyDeviationPct = 0.1,
                WithinTolerance = true,
                SerialNumber = "SN123"
            }
        };
        var record = new TestRecord
        {
            RecId = "R-SUP",
            ModelName = "M-SUP",
            Standard = "EU",
            Unit = "L/s",
            TestValue = "OK",
            SpecSnapshotJson = snap.ToJson()
        };

        var english = new TestReportDataBuilder().Build(record, null, ReportTexts.Default);
        Assert.Contains("max ΔV 0.4%", english.SupplySummary);
        Assert.Contains("max Δf 0.1%", english.SupplySummary);
        Assert.Contains("(within tolerance)", english.SupplySummary);
        Assert.Contains("SN SN123", english.SupplySummary);

        var zh = ReportTexts.Default with
        {
            SupplyRelay = "继电器",
            SupplyMaxVoltageDeviation = "最大电压偏差",
            SupplyMaxFrequencyDeviation = "最大频率偏差",
            SupplyWithinTolerance = "在容差内",
            SupplyOutOfTolerance = "超出容差",
            SupplySerialNumber = "序列号"
        };
        var localized = new TestReportDataBuilder().Build(record, null, zh);
        Assert.Contains("最大电压偏差 0.4%", localized.SupplySummary);
        Assert.Contains("最大频率偏差 0.1%", localized.SupplySummary);
        Assert.Contains("(在容差内)", localized.SupplySummary);
        Assert.Contains("序列号 SN123", localized.SupplySummary);
        Assert.DoesNotContain("within tolerance", localized.SupplySummary);

        // 继电器模式：本地化“继电器”后缀
        snap.Supply = new SupplySnapshot { Mode = "Relay", Device = "IO" };
        record.SpecSnapshotJson = snap.ToJson();
        var relay = new TestReportDataBuilder().Build(record, null, zh);
        Assert.Equal("IO (继电器)", relay.SupplySummary);

        // 超容差场景使用本地化的超差文案
        snap.Supply = new SupplySnapshot
        {
            Mode = "Programmable",
            Device = "PSU",
            SetVoltage = 24,
            SetFrequencyHz = 0,
            SetCurrentLimitA = 5,
            WithinTolerance = false
        };
        record.SpecSnapshotJson = snap.ToJson();
        var outOfTolerance = new TestReportDataBuilder().Build(record, null, zh);
        Assert.Contains("(超出容差)", outOfTolerance.SupplySummary);
    }

    private static async Task<(TestRecord? Record, SpecSnapshot? Spec)> RunDeclaredJudgementAsync(bool participate)
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = BuildWideModel(
            standard: TestStandard.EU,
            voltage: 230,
            frequency: 50,
            flowUnit: FlowUnit.LiterPerSecond,
            supplyType: PowerSupplyType.Ac,
            supplyMode: SupplyMode.Auto);
        // 实测全开输入功率远高于 10 W × 1.1，确保申报值核查必然超差
        model.DeclaredInputPowerW = 10;
        model.DeclaredVerificationTolerancePct = 10;
        model.DeclaredValuesParticipateInJudgement = participate;

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, Amend3a(), Amend3b(120));

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(230, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);
        var spec = record == null ? null : SpecSnapshot.TryParse(record.SpecSnapshotJson);
        return (record, spec);
    }

    [Fact]
    public async Task Migrations_ApplyFromScratch_AndPersistStandardAndSupplyColumns()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ots_std_mig_{Guid.NewGuid():N}.db");
        try
        {
            var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<OnlineTestSystem.Data.Db.AppDbContext>()
                .UseSqlite($"Data Source={path}")
                .Options;

            await using (var db = new OnlineTestSystem.Data.Db.AppDbContext(options))
            {
                await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.MigrateAsync(db.Database);
            }

            await using (var db = new OnlineTestSystem.Data.Db.AppDbContext(options))
            {
                db.VacuumSettings.Add(new VacuumModelSetting
                {
                    ModelName = "MIG-US",
                    Standard = TestStandard.US,
                    FlowUnit = FlowUnit.Cfm,
                    RotateVol = 120,
                    RatedFrequencyHz = 60,
                    VoltageTolerancePct = 1,
                    FrequencyTolerancePct = 1,
                    SupplyMode = SupplyMode.Programmable,
                    DeclaredInputPowerW = 650,
                    DeclaredVerificationTolerancePct = 8,
                    IsBatteryProduct = true,
                    RatedVoltageMin = 110,
                    RatedVoltageMax = 130,
                    DeclaredValuesParticipateInJudgement = true
                });
                await db.SaveChangesAsync();
            }

            await using (var db = new OnlineTestSystem.Data.Db.AppDbContext(options))
            {
                var loaded = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
                    .SingleAsync(db.VacuumSettings, x => x.ModelName == "MIG-US");
                Assert.Equal(TestStandard.US, loaded.Standard);
                Assert.Equal(FlowUnit.Cfm, loaded.FlowUnit);
                Assert.Equal(60, loaded.RatedFrequencyHz);
                Assert.Equal(1, loaded.VoltageTolerancePct);
                Assert.Equal(1, loaded.FrequencyTolerancePct);
                Assert.Equal(SupplyMode.Programmable, loaded.SupplyMode);
                Assert.Equal(650, loaded.DeclaredInputPowerW);
                Assert.Equal(8, loaded.DeclaredVerificationTolerancePct);
                Assert.True(loaded.IsBatteryProduct);
                Assert.Equal(110, loaded.RatedVoltageMin);
                Assert.Equal(130, loaded.RatedVoltageMax);
                Assert.Equal(120, loaded.EffectiveTestVoltage);
                Assert.True(loaded.DeclaredValuesParticipateInJudgement);
            }
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task Repository_QueryRecords_FiltersByStandard()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ots_std_repo_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<OnlineTestSystem.Data.Db.AppDbContext>()
                .UseSqlite($"Data Source={path}")
                .Options;
            var factory = new SimpleDbFactory(options);
            await using (var db = factory.CreateDbContext())
                await DatabaseInitializer.InitializeAsync(db);

            var repo = new OnlineTestRepository(factory);
            foreach (var (recId, standard) in new[] { ("R-CN", "CN"), ("R-EU", "EU"), ("R-US", "US") })
            {
                await repo.RecordTestResultAndUpdateStatsAsync(new TestRecord
                {
                    RecId = recId,
                    Sn = "SN-" + recId,
                    ModelName = "STD-REPO",
                    LineNum = 1,
                    Standard = standard,
                    TestValue = "OK",
                    AddTime = DateTime.Now
                });
            }

            var us = await repo.QueryRecordsAsync(new HistoryRecordQuery(Standard: "US"));
            Assert.Single(us);
            Assert.Equal("R-US", us[0].RecId);

            var eu = await repo.QueryRecordsAsync(new HistoryRecordQuery(Standard: "EU"));
            Assert.Single(eu);
            Assert.Equal("R-EU", eu[0].RecId);

            var all = await repo.QueryRecordsAsync(new HistoryRecordQuery());
            Assert.Equal(3, all.Count);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public async Task ModelReference_VacuumConvertsBetweenKpaAndInH2O()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ots_std_ref_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<OnlineTestSystem.Data.Db.AppDbContext>()
                .UseSqlite($"Data Source={path}")
                .Options;
            var factory = new SimpleDbFactory(options);
            await using (var db = factory.CreateDbContext())
                await DatabaseInitializer.InitializeAsync(db);

            // 美标记录：标准冻结在快照里（即使记录列写成 CN 也要按快照 US 解释为 inH₂O）
            var usSnap = SpecSnapshot.From(
                new VacuumModelSetting { Standard = TestStandard.US },
                new CalibrationProfile()).ToJson();

            await using (var db = factory.CreateDbContext())
            {
                db.VacuumSettings.AddRange(
                    new VacuumModelSetting { ModelName = "REF-CN", Standard = TestStandard.CN, FlowUnit = FlowUnit.LiterPerSecond },
                    new VacuumModelSetting { ModelName = "REF-US", Standard = TestStandard.US, FlowUnit = FlowUnit.Cfm });
                await db.SaveChangesAsync();

                foreach (string modelName in new[] { "REF-CN", "REF-US" })
                {
                    db.TestRecords.AddRange(
                        new TestRecord
                        {
                            RecId = modelName + "-CN",
                            Sn = "S1",
                            ModelName = modelName,
                            LineNum = 1,
                            Standard = "CN",
                            Unit = "L/s",
                            TestOpenVac = 10,
                            TestOpenPower = 600,
                            TestValue = "OK",
                            AddTime = DateTime.Now.AddMinutes(-2)
                        },
                        new TestRecord
                        {
                            RecId = modelName + "-US",
                            Sn = "S2",
                            ModelName = modelName,
                            LineNum = 1,
                            Standard = "CN",
                            Unit = "CFM",
                            TestOpenVac = 40.1463, // = 10 kPa in inH₂O
                            TestOpenPower = 600,
                            TestValue = "OK",
                            AddTime = DateTime.Now.AddMinutes(-1),
                            SpecSnapshotJson = usSnap
                        });
                }
                await db.SaveChangesAsync();
            }

            var service = new ModelReferenceDataService(factory);

            // 国标配方：美标记录 40.1463 inH₂O 应换算回 10 kPa 后再统计
            var cnReport = await service.BuildAsync("REF-CN", 10);
            var cnVac = cnReport.Stats.Single(s => s.Step == TestSteps.Open && s.Item == JudgeItemKeys.Vacuum);
            Assert.Equal(2, cnVac.Count);
            Assert.Equal(10, cnVac.Mean, 2);
            Assert.Equal(PressureUnit.KPa, cnReport.VacuumUnit);

            // 美标配方：国标记录 10 kPa 应换算为 ~40.15 inH₂O 后再统计
            var usReport = await service.BuildAsync("REF-US", 10);
            var usVac = usReport.Stats.Single(s => s.Step == TestSteps.Open && s.Item == JudgeItemKeys.Vacuum);
            Assert.Equal(2, usVac.Count);
            Assert.Equal(40.1463, usVac.Mean, 3);
            Assert.Equal(PressureUnit.InH2O, usReport.VacuumUnit);
            Assert.Equal(FlowUnit.Cfm, usReport.FlowUnit);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private sealed class SimpleDbFactory(DbContextOptions<OnlineTestSystem.Data.Db.AppDbContext> options)
        : IDbContextFactory<OnlineTestSystem.Data.Db.AppDbContext>
    {
        public OnlineTestSystem.Data.Db.AppDbContext CreateDbContext() => new(options);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────

    private static VacuumModelSetting BuildWideModel(
        TestStandard standard,
        double voltage,
        double frequency,
        FlowUnit flowUnit,
        PowerSupplyType supplyType,
        SupplyMode supplyMode,
        bool enableEta1 = false)
    {
        var model = new VacuumModelSetting
        {
            ModelName = "STD-TEST",
            Standard = standard,
            RotateVol = voltage,
            RatedFrequencyHz = frequency,
            FlowUnit = flowUnit,
            PowerSupplyType = supplyType,
            SupplyMode = supplyMode,
            VoltageTolerancePct = 1.0,
            FrequencyTolerancePct = 1.0,
            LegacyDivideMaxHBy3 = true,
            EnableOpenTest = true,
            EnableEta1Test = enableEta1,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            QTime = 1,
            EtaTime = 1,
            VacTime = 1,
            OpenHosize = 50,
            PHosize = 19,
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

    private static CalibrationProfile Amend3b(double standardVoltage)
        => new() { ProfileKey = "Amend3b", StandardVoltage = standardVoltage };

    /// <summary>模拟电源回读电压漂移（比例系数），用于验证容差监控。</summary>
    private sealed class VoltageDriftAcSource : IAcPowerSource
    {
        private readonly IAcPowerSource _inner;
        private readonly double _factor;

        public VoltageDriftAcSource(IAcPowerSource inner, double factor)
        {
            _inner = inner;
            _factor = factor;
        }

        public bool IsConnected => _inner.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => _inner.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => _inner.DisconnectAsync();

        public async Task<AcPowerReading?> ReadAsync(CancellationToken ct = default)
        {
            var r = await _inner.ReadAsync(ct);
            if (!r.HasValue) return r;
            var v = r.Value;
            return v with { VoltageRms = v.VoltageRms * _factor };
        }

        public Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default) => _inner.SetFrequencyAsync(hertz, ct);
        public Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default) => _inner.SetVoltageAsync(volts, ct);
        public Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default) => _inner.SetHighRangeVoltageAsync(volts, ct);
        public Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default) => _inner.SetMaxCurrentAsync(amps, ct);
        public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default) => _inner.SetOutputAsync(on, ct);
        public Task<bool> ClearFaultAsync(CancellationToken ct = default) => _inner.ClearFaultAsync(ct);
        public Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default) => _inner.ReadSerialNumberAsync(ct);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
