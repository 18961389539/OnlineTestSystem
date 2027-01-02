using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

public class TestEngineMockTests
{
    /// <summary>监控循环的心跳间隔是 300ms；等 3 个心跳用于「确认某事没有发生」的断言。</summary>
    private static readonly TimeSpan MonitorHeartbeatWindow = TimeSpan.FromMilliseconds(900);

    [Fact]
    public async Task MonitorLoopAsync_WhenElectricReadingSucceeds_PublishesReadTimestamp()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(new VacuumModelSetting { RotateVol = 220 }, settings, new CalibrationProfile(), new CalibrationProfile());

        var snapshotReady = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.LiveElectricUpdatedAt is not null)
                snapshotReady.TrySetResult(snapshot);
        };

        var startedAt = DateTimeOffset.UtcNow;
        engine.StartMonitor();
        TestSnapshot snapshot;
        try
        {
            snapshot = await snapshotReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await engine.StopMonitorAsync();
        }

        Assert.NotNull(snapshot.LiveElectricUpdatedAt);
        Assert.True(snapshot.IsLiveElectricAvailable);
        Assert.InRange(snapshot.LiveElectricUpdatedAt.Value, startedAt, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task MonitorLoopAsync_WhenElectricReadingFails_PublishesUnavailableStatus()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, new UnavailableElectricMeter(), hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(new VacuumModelSetting { RotateVol = 220 }, settings, new CalibrationProfile(), new CalibrationProfile());

        var snapshotReady = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.IsLiveElectricAvailable == false)
                snapshotReady.TrySetResult(snapshot);
        };

        engine.StartMonitor();
        try
        {
            var snapshot = await snapshotReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(snapshot.IsLiveElectricAvailable);
            Assert.Null(snapshot.LiveElectricUpdatedAt);
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task MonitorLoopAsync_WhenElectricReadThrows_PublishesUnavailableStatus()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, new ThrowingElectricMeter(), hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(new VacuumModelSetting { RotateVol = 220 }, settings, new CalibrationProfile(), new CalibrationProfile());

        var snapshotReady = new TaskCompletionSource<TestSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.IsLiveElectricAvailable == false)
                snapshotReady.TrySetResult(snapshot);
        };

        engine.StartMonitor();
        try
        {
            var snapshot = await snapshotReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(snapshot.IsLiveElectricAvailable);
            Assert.Null(snapshot.LiveElectricUpdatedAt);
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task MonitorLoopAsync_RecordsPartialEnvironmentFallbackWithoutCallingItMeasured()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            DefaultPressureKpa = 101.3
        };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(
            hw.IO,
            hw.Pressure,
            hw.Electric,
            new InvalidPressureEnvironmentSensor());
        engine.UpdateConfiguration(
            new VacuumModelSetting
            {
                RotateVol = 220,
                EnvironmentRequirementMode = EnvironmentRequirement.RequireMeasured
            },
            settings,
            new CalibrationProfile(),
            new CalibrationProfile());

        var snapshotReady = new TaskCompletionSource<TestSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Environment.Source == "Mixed")
                snapshotReady.TrySetResult(snapshot);
        };

        engine.StartMonitor();
        try
        {
            var snapshot = await snapshotReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(EnvironmentDataQuality.Mixed, snapshot.Environment.Quality);
            Assert.Equal("Pressure", snapshot.Environment.FallbackFields);
            Assert.Equal(settings.DefaultPressureKpa, snapshot.Environment.AtmosphericPressure);
        }
        finally
        {
            hw.MockState.CleanerPoweredOn = false;
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WithMockHardware_CompletesOkButNeverLightsGreen()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MOCK",
            MotorModel = "MM-MOCK",
            ProductName = "MOCK PRODUCT",
            ProductModel = "PM-MOCK",
            // 测试项开关与真空口径自 v2 起随配方走（TestEngine 从 _model 读取）
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = true,
            // 老程序口径：每孔自动读 5 次，去掉一个最大值和一个最小值后求平均
            LegacyDivideMaxHBy3 = true,
            OpenPowerLo = 100,
            OpenPowerHi = 1000,
            QLo = 10,
            QHi = 150,
            OpenCurLo = 1,
            OpenCurHi = 10,
            P2Lo = 20,
            P2Hi = 800,
            EfficLo = 5,
            EfficHi = 90,
            VacuumLo = 2,
            VacuumHi = 40,
            QTime = 1,
            EtaTime = 1,
            VacTime = 1,
            OpenHosize = 50,
            PHosize = 19,
            RotateVol = 220,
            FlowUnit = FlowUnit.LiterPerSecond,
            NgTime = 1
        };

        // v3：六组限值随步骤独立。Mock 在全开阶段的真空度只有 1.85/3≈0.6 kPa，
        // 不能沿用全闭那套 2~40，否则按「每步都判定」的新规则会被判 NG。
        // 这里只放宽新增判定项，原有的功率/电流/吸入功率/效率限值保持不动，
        // 以免把「happy path 能过」的测试变成「限值随便填」。
        model.EnsureStepLimits();
        var openStep = model.GetStepLimit(TestSteps.Open);
        openStep.VacLo = 0;
        openStep.VacHi = 10;
        var eta1Step = model.GetStepLimit(TestSteps.Eta1);
        eta1Step.PowerLo = 0;
        eta1Step.PowerHi = 5000;
        eta1Step.CurLo = 0;
        eta1Step.CurHi = 50;
        eta1Step.QLo = 0;
        eta1Step.QHi = 500;
        eta1Step.VacLo = 0;
        eta1Step.VacHi = 200;
        var vacStep = model.GetStepLimit(TestSteps.Vac);
        vacStep.PowerLo = 0;
        vacStep.PowerHi = 5000;
        vacStep.CurLo = 0;
        vacStep.CurHi = 50;

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model,
            settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue);
        // 报表参数随测试记录冻结（老程序 APRecHead 同名字段）
        Assert.Equal("MM-MOCK", record.MotorModel);
        Assert.Equal("MOCK PRODUCT", record.ProductName);
        Assert.Equal("PM-MOCK", record.ProductModel);
        Assert.True(record.TestOpenPower > 0);
        Assert.True(record.TestQ > 0);
        Assert.True(record.TestP2 > 0);
        Assert.True(record.TestVacuum > 0);
        // v3.3：全开/全闭的派生量必须落库，否则报告与回算都看不到
        Assert.True(record.TestOpenVac > 0, "open vacuum must be persisted");
        Assert.True(record.TestOpenP2 > 0, "open inlet power must be persisted");
        Assert.True(record.TestOpenEta > 0, "open efficiency must be persisted");
        Assert.True(record.TestVacPower > 0, "closed power must be persisted");
        Assert.True(record.TestVacCurrent > 0, "closed current must be persisted");
        // 锁定老程序口径：5 次采样去掉最大/最小后求平均，全闭真空度 Mock 原始值约 16.8 kPa，
        // 结果应落在 16.4~17.2（若误回退成 max/3 会落在 5.2~6.1）
        Assert.InRange(record.TestVacuum, 16.4, 17.2);
        // 模拟测试 + 无正式落库订阅：测量判定仍为 OK，但测试无效、未保存、禁止放行，绿灯绝不能亮。
        Assert.Equal(JudgementStatus.Ok, engine.CurrentSnapshot.OverallStatus);
        Assert.True(engine.CurrentOutcome.IsSimulation);
        Assert.Equal(TestValidity.Invalid, engine.CurrentSnapshot.TestValidity);
        Assert.Equal(DataSaveStatus.Pending, engine.CurrentSnapshot.SaveStatus);
        Assert.Equal(ReleaseDecision.Forbidden, engine.CurrentSnapshot.ReleaseDecision);
        Assert.False(hw.MockState.GreenLightOn);
        Assert.False(hw.MockState.RedLightOn);
    }

    /// <summary>
    /// 判定项开关：同一组超差数据，勾着就是 NG，取消勾选后不参与判定 ——
    /// 但实测值仍然写进记录（「不判但仍记录」是产品约定，不能退化成不测）。
    /// </summary>
    [Fact]
    public async Task RunSingleTestSequence_UnjudgedItem_DoesNotFailButIsStillRecorded()
    {
        static VacuumModelSetting BuildModel()
        {
            var model = new VacuumModelSetting
            {
                ModelName = "TEST-TOGGLE",
                EnableOpenTest = true,
                EnableVacTest = true,
                LegacyDivideMaxHBy3 = true,
                OpenPowerLo = 0,
                OpenPowerHi = 5000,
                QLo = 0,
                QHi = 500,
                OpenCurLo = 0,
                OpenCurHi = 50,
                VacuumLo = 2,
                VacuumHi = 40,
                QTime = 1,
                VacTime = 1,
                OpenHosize = 50,
                RotateVol = 220,
                FlowUnit = FlowUnit.LiterPerSecond,
                NgTime = 1
            };
            model.EnsureStepLimits();
            // Mock 在全开阶段的真空度只有 1.85/3≈0.6 kPa，放宽全开真空度，
            // 让本用例的 NG 只可能来自「全闭功率」这一项。
            var open = model.GetStepLimit(TestSteps.Open);
            open.VacLo = 0;
            open.VacHi = 10;
            // 全闭功率限值故意设成不可能通过，用来验证「关掉判定后不再拦」
            var vac = model.GetStepLimit(TestSteps.Vac);
            vac.PowerLo = 10000;
            vac.PowerHi = 20000;
            return model;
        }

        static TestEngine BuildEngine(HardwareManager hw, VacuumModelSetting model, AppRuntimeSettings settings)
        {
            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            engine.UpdateConfiguration(
                model, settings,
                new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
                new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });
            return engine;
        }

        var settings = new AppRuntimeSettings { UseMockHardware = true };

        // ① 勾着判定 → 功率远超上限，整机 NG
        await using (var hw = new HardwareManager())
        {
            var model = BuildModel();
            await hw.ApplySettingsAsync(settings, model.RotateVol);
            hw.MockState.CleanerPoweredOn = true;

            var ngEngine = BuildEngine(hw, model, settings);
            // 判定项 NG 会先停机等待人工确认；本用例只验证判定口径，收到停机即按「结束判 NG」确认。
            ngEngine.SnapshotUpdated += s =>
            {
                if (s.Phase == TestPhase.WaitingNgConfirm) ngEngine.EndTestAsNgAfterHold();
            };
            var record = await ngEngine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3),
                CancellationToken.None);

            Assert.NotNull(record);
            Assert.Equal("NG", record.TestValue);
        }

        // ② 关掉「全闭·功率」判定 → 同样数据判 OK，但功率值照样落库
        await using (var hw = new HardwareManager())
        {
            var model = BuildModel();
            var vac = model.GetStepLimit(TestSteps.Vac);
            vac.JudgedItems = TestSteps.FormatItems(
                TestSteps.DefaultItems(TestSteps.Vac).Where(x => x != JudgeItemKeys.Power));

            await hw.ApplySettingsAsync(settings, model.RotateVol);
            hw.MockState.CleanerPoweredOn = true;

            var record = await BuildEngine(hw, model, settings).RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3),
                CancellationToken.None);

            Assert.NotNull(record);
            Assert.Equal("OK", record.TestValue);
            // 记录里仍有全闭真空度，说明「不判」不等于「不测」
            Assert.True(record.TestVacuum > 0);
        }
    }

    /// <summary>
    /// 仅测量模式：判定项被全部关闭，不产生任何 StepJudgement，但每个执行步骤的六项实测值
    /// 仍必须写进快照的 StepMeasurements，供测量区在「仅测量」模式下显示真实数字。
    /// </summary>
    [Fact]
    public async Task RunSingleTestSequence_MeasurementOnly_PublishesMeasuredValuesWithoutJudgements()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MEASURE-ONLY",
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            MeasurementOnlyMode = true,
            LegacyDivideMaxHBy3 = true,
            OpenPowerLo = 0,
            OpenPowerHi = 5000,
            QLo = 0,
            QHi = 500,
            OpenCurLo = 0,
            OpenCurHi = 50,
            VacuumLo = 0,
            VacuumHi = 100,
            QTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            FlowUnit = FlowUnit.LiterPerSecond,
            NgTime = 1
        };
        model.EnsureStepLimits();
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var snapshot = engine.CurrentSnapshot;
        Assert.Equal(JudgementStatus.NotTested, snapshot.OverallStatus);
        Assert.Empty(snapshot.StepJudgements);

        // 仅全开步骤执行：应记录该步骤的六项实测值（含不参与判定的吸入功率/效率等）
        Assert.Equal(6, snapshot.StepMeasurements.Count);
        Assert.All(snapshot.StepMeasurements, m => Assert.Equal(TestSteps.Open, m.Step));
        Assert.All(snapshot.StepMeasurements, m => Assert.True(double.IsFinite(m.Value)));
        Assert.Equal(
            TestSteps.ItemOrder.OrderBy(x => x),
            snapshot.StepMeasurements.Select(m => m.ItemKey).OrderBy(x => x));
    }

    /// <summary>
    /// 步骤顺序可配：把全闭排到全开前面，两个步骤都必须真的执行，
    /// 且顺序要冻结进规格快照（否则事后无法解释「为什么先测的全闭」）。
    /// </summary>
    [Fact]
    public async Task RunSingleTestSequence_RespectsConfiguredStepOrder()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-ORDER",
            EnableOpenTest = true,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = true,
            OpenPowerLo = 0,
            OpenPowerHi = 5000,
            QLo = 0,
            QHi = 500,
            OpenCurLo = 0,
            OpenCurHi = 50,
            VacuumLo = 2,
            VacuumHi = 40,
            QTime = 1,
            VacTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            FlowUnit = FlowUnit.LiterPerSecond,
            NgTime = 1,
            StepOrder = $"{TestSteps.Vac},{TestSteps.Open}"
        };
        model.EnsureStepLimits();
        var openStep = model.GetStepLimit(TestSteps.Open);
        openStep.VacLo = 0;
        openStep.VacHi = 10;

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue);
        Assert.True(record.TestQ > 0, "full-open step must still run");
        Assert.True(record.TestVacuum > 0, "full-closed step must still run");

        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        // 快照只冻结启用步骤的执行顺序：本用例只开了全开与全堵，效率档不应出现在里面。
        Assert.Equal($"{TestSteps.Vac},{TestSteps.Open}", snapshot!.StepOrder);
    }

    [Fact]
    public async Task UpdateConfiguration_WithNoEnabledSteps_FailsBeforeAnyOutputChanges()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MOCK-NOSTEP",
            // 全部测试项关闭 → 引擎应中止并提示
            EnableOpenTest = false,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false
        };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var ex = Assert.Throws<TestConfigurationException>(
            () => engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile()));

        Assert.Contains("no enabled test steps", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(hw.MockState.GreenLightOn);
    }

    /// <summary>
    /// 未启用步骤的时长/孔径留 0 是合法占位，旧版 ini 或历史配方中仍会出现。
    /// 若在**启动装载**时就无条件校验，这类配方会直接让应用起不来，
    /// 无法进入页面修复；启用步骤时则必须同时提供有效参数。
    /// </summary>
    [Fact]
    public void UpdateConfiguration_ToleratesZeroedParametersOfDisabledSteps()
    {
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-DISABLED-STEP-DEFAULTS",
            EnableOpenTest = true, EnableEta1Test = false, EnableEta2Test = false,
            EnableEta3Test = false, EnableVacTest = false,
            QTime = 1, EtaTime = 1, VacTime = 1, OpenHosize = 50, PHosize = 19, RotateVol = 220,
            EtaTime2 = 0, EtaTime3 = 0, PHosize2 = 0, PHosize3 = 0,
            OpenPowerLo = 100, OpenPowerHi = 1000,
            QLo = 10, QHi = 150,
            OpenCurLo = 1, OpenCurHi = 10
        };

        // 不抛异常即视为通过（校验器是纯函数，用静态入口直调即可）
        TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile());

        // 一旦启用该步骤，同样的 0 就必须报错——拦的是真错，不是占位
        model.EnableEta3Test = true;
        var ex = Assert.Throws<TestConfigurationException>(
            () => TestConfigurationValidator.Validate(
                model, settings,
                new CalibrationProfile { ProfileKey = "Amend3a" },
                new CalibrationProfile { ProfileKey = "Amend3b" }));
        Assert.Contains("EtaTime3", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 校验器与配方页同口径：停用步骤的 0 时长/孔径/倒挂限值都不拦；
    /// 启用步骤里只有参与判定的指标才要求下限 ≤ 上限（只测不判的指标不设约束）。
    /// </summary>
    [Fact]
    public void Validator_IgnoresDisabledStepPlaceholdersAndNonJudgedLimits()
    {
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "DISABLED-STEP-PLACEHOLDERS",
            RotateVol = 220,
            EnableOpenTest = false,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = true,
            QTime = 0,
            EtaTime = 0,
            EtaTime2 = 0,
            EtaTime3 = 0,
            OpenHosize = 0,
            PHosize = 0,
            PHosize2 = 0,
            PHosize3 = 0,
            VacTime = 1,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits.Where(s => s.Step != TestSteps.Vac))
        {
            limit.PowerLo = 900;
            limit.PowerHi = 100;
            limit.VacLo = 40;
            limit.VacHi = 2;
        }
        var vac = model.GetStepLimit(TestSteps.Vac);
        vac.PowerLo = 0;
        vac.PowerHi = 1000;
        vac.CurLo = 0;
        vac.CurHi = 50;
        vac.VacLo = 2;
        vac.VacHi = 40;

        TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile());

        // 启用步骤里参与判定的指标倒挂仍必须拦住
        vac.VacLo = 40;
        vac.VacHi = 2;
        var ex = Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile()));
        Assert.Contains("Vac", ex.Message, StringComparison.Ordinal);

        // 取消该指标判定（只测不判）后不再拦截
        vac.JudgedItems = $"{JudgeItemKeys.Power},{JudgeItemKeys.Current}";
        TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile());
    }

    /// <summary>直流/电池产品不要求频率&gt;0（界面隐藏该字段，解析器按 0 使用）；交流仍必须 &gt;0。</summary>
    [Fact]
    public void Validator_DoesNotRequireFrequencyForDcSupply()
    {
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "DC-NO-FREQ",
            PowerSupplyType = PowerSupplyType.Dc,
            IsBatteryProduct = true,
            RatedFrequencyHz = 0,
            RotateVol = 24,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            NgTime = 1
        };
        TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile());

        model.PowerSupplyType = PowerSupplyType.Ac;
        model.IsBatteryProduct = false;
        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile()));
    }

    /// <summary>复位电流必须 &gt;0；连续有效时间 0 ms（立即确认）合法，与引擎 Math.Max(0, ...) 一致。</summary>
    [Fact]
    public void Validator_StartGuard_AllowsZeroHold_AndRejectsZeroResetThreshold()
    {
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        VacuumModelSetting Build() => new()
        {
            ModelName = "START-GUARD",
            RotateVol = 220,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            NgTime = 1
        };

        var zeroHold = Build();
        zeroHold.StartCurrentHoldMs = 0;
        TestConfigurationValidator.Validate(zeroHold, settings, new CalibrationProfile(), new CalibrationProfile());

        var zeroReset = Build();
        zeroReset.PowerOffResetCurrentA = 0;
        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(zeroReset, settings, new CalibrationProfile(), new CalibrationProfile()));
    }

    private sealed class UnavailableElectricMeter : IElectricMeter
    {
        public bool IsConnected => false;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ElectricReading?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ThrowingElectricMeter : IElectricMeter
    {
        public bool IsConnected => false;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromException<ElectricReading?>(new InvalidOperationException("Read failed."));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ThrowDuringTestElectricMeter : IElectricMeter
    {
        public bool ThrowNext { get; set; }
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
        {
            if (ThrowNext)
            {
                ThrowNext = false;
                return Task.FromException<ElectricReading?>(new IOException("serial disconnected during test"));
            }
            return Task.FromResult<ElectricReading?>(
                new ElectricReading(220, 3.45, 690, 50));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InvalidPressureEnvironmentSensor : ITempHumiSensor
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<EnvironmentReading?>(
                new EnvironmentReading(24, 50, 150, "Sensor", EnvironmentDataQuality.Measured));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WithLegacyDivideDisabled_UsesRawMaxVacuum()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MOCK-RAW",
            EnableOpenTest = false,
            EnableEta1Test = false,
            EnableVacTest = true,
            LegacyDivideMaxHBy3 = false,
            VacuumLo = 2,
            VacuumHi = 40,
            VacTime = 1,
            RotateVol = 220,
            NgTime = 1
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // 关闭老程序聚合开关后取采样最大值本身（备选口径）
        Assert.InRange(record.TestVacuum, 16.4, 17.2);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_EfficiencyIgnoresKp2Calibration()
    {
        // VB6 的 ComputeEta 读的是原始 g_AirPara.TestP2（modAirParaCompute.bas:58-64），
        // KP2 只写进显示副本 m_EtaTestVal.P2，从未写回。因此效率分子不得乘 KP2。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MOCK-KP2",
            EnableOpenTest = false,
            EnableEta1Test = true,
            EnableVacTest = false,
            LegacyDivideMaxHBy3 = true,
            P2Lo = 20,
            P2Hi = 800,
            EfficLo = 5,
            EfficHi = 90,
            EtaTime = 1,
            PHosize = 19,
            RotateVol = 220,
            NgTime = 1
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        const double kp2 = 1.5;
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model,
            settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220, KP2 = kp2, KEta = 1.0 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // 吸入功率显示值含 KP2
        double rawP2 = record.TestP2 / kp2;
        // 效率必须基于未校准的 rawP2 计算（使用容差避免随机噪声落在 .x5 四舍五入边界抖动）
        double expectedEta = rawP2 / record.TestPow1 * 100.0;
        Assert.InRange(Math.Abs(record.TestEta - expectedEta), 0, 0.05);
    }

    [Fact]
    public async Task HardwareManager_ApplySettings_WithMissingPortsDoesNotThrow_AndForcesKpaInMock()
    {
        // 真实模式下 ApplySettingsAsync 会先自动探测本机串口；单元测试必须隔离真实设备，
        // 否则本机恰好插着设备时探测会改写配置端口，测试结果随环境漂移且被串口扫描拖慢。
        await using var hw = CreateOfflineHardwareManager();
        hw.MockState.CurrentUnit = PressureUnit.InH2O;

        var mockErrors = await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);
        Assert.Empty(mockErrors);
        Assert.Equal(PressureUnit.KPa, hw.MockState.CurrentUnit);

        var realErrors = await hw.ApplySettingsAsync(new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            Com218A = "COM251",
            ComZWD415 = "COM252",
            ComPowerSupply = "COM253",
            ComAcPowerSource = "COM254",
            ComDwsp = "COM255"
        }, 220);
        // 六台常驻设备（IO / 218A / ZWD415 / BDSWL / PSU / HEC-1110）全部离线或探测无应答
        Assert.Equal(6, realErrors.Count);
        Assert.Equal(6, hw.LastConnectionErrors.Count);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenPowerOffDuringWait_AbortsAndFails()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 4, OpenHosize = 50, RotateVol = 220,
            EnableOpenTest = true, EnableVacTest = false
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        engine.SnapshotUpdated += snapshot =>
        {
            // 供电已启动后模拟产品中途掉电
            if (snapshot.Phase == TestPhase.WaitingStabilize)
                hw.MockState.CleanerPoweredOn = false;
        };

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenCancelledDuringWait_ResetsOutputsAndFails()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 4, OpenHosize = 50, RotateVol = 220,
            EnableOpenTest = true, EnableVacTest = false
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        var stabilizing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Phase == TestPhase.WaitingStabilize)
                stabilizing.TrySetResult();
        };

        using var cts = new CancellationTokenSource();
        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            cts.Token);
        await stabilizing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        var record = await run;

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Equal(JudgementStatus.NotTested, engine.CurrentSnapshot.OverallStatus);
        Assert.Contains("cancel", engine.CurrentSnapshot.StepMessage, StringComparison.OrdinalIgnoreCase);
        // 安全复位 = 四路堵孔气缸全部缩回（所有孔通大气），不能落回任何步骤的气缸姿态。
        Assert.False(hw.MockState.OpenCylinderOn);
        Assert.False(hw.MockState.EtaCylinderOn);
        Assert.False(hw.MockState.EtaCylinder2On);
        Assert.False(hw.MockState.EtaCylinder3On);
        Assert.False(hw.MockState.RedLightOn);
        Assert.False(hw.MockState.GreenLightOn);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenBarcodeCancelled_DoesNotSave()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220,
            EnableOpenTest = true, EnableVacTest = false
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        bool saved = false;
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            IsUseBarcodeEnabled = () => true,
            GetCurrentBarcode = () => string.Empty
        };
        engine.RequestBarcodeAsync += () => Task.FromResult<string?>(null);
        engine.TestCompletedAsync += _ => { saved = true; return Task.CompletedTask; };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.False(saved);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_CapturesBarcodeWhenTestStarts()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220,
            EnableOpenTest = true, EnableVacTest = false
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        string barcode = "ORIGINAL-SN";
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            IsUseBarcodeEnabled = () => true,
            GetCurrentBarcode = () => barcode
        };
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Phase == TestPhase.StartingStep)
                started.TrySetResult();
        };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        barcode = "CHANGED-SN";

        var record = await run;

        Assert.NotNull(record);
        Assert.Equal("ORIGINAL-SN", record.Sn);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenRelayFails_AbortsWithoutSavingRecord()
    {
        // 回归 P0-6：VB6 把 OperateOnOff 返回值全部丢弃，板卡掉线时气缸不动但流程照走完，
        // 会基于错误气路算出结果并写库、判 OK/NG。现在继电器失败必须中止且不保存记录。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            QTime = 1, EtaTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            EnableOpenTest = true, EnableEta1Test = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 两孔位组合下全开步骤两路均为 OFF（初始化可成功）；效率1 步骤才需要 Y4=ON，这里让它失败
        var io = new FailingIoController(hw.IO, failChannel: 4, failWhenOn: true);

        bool saved = false;
        var logs = new List<string>();
        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.LogMessage += m => logs.Add(m);
        engine.TestCompletedAsync += _ => { saved = true; return Task.CompletedTask; };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.False(saved);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Contains(logs, m => m.Contains("Relay channel 4"));
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenCylinderInitFails_AbortsImmediately()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 初始化安全复位要把全开气缸 Y3 置 OFF（缩回），让这一路缩回失败 → 测试不得开始
        var io = new FailingIoController(hw.IO, failChannel: 3, failWhenOn: false);

        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(TestPhase.Unsafe, engine.CurrentSnapshot.Phase);
        Assert.False(engine.CurrentSnapshot.OutputsSafe);
        Assert.Contains("powered off", engine.CurrentSnapshot.StepMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenMeterThrows_ResetsOutputsAndDoesNotSave()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 2, OpenHosize = 50, RotateVol = 220,
            EnableOpenTest = true, EnableVacTest = false
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        bool saved = false;
        var engine = new TestEngine(
            hw.IO,
            hw.Pressure,
            new ThrowingElectricMeter(),
            hw.TempHumi);
        engine.TestCompletedAsync += _ => { saved = true; return Task.CompletedTask; };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.False(saved);
        Assert.False(engine.IsTesting);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.True(engine.CurrentSnapshot.OutputsSafe);
        // 安全复位 = 四路堵孔气缸全部缩回（所有孔通大气），不能落回任何步骤的气缸姿态。
        Assert.False(hw.MockState.OpenCylinderOn);
        Assert.False(hw.MockState.EtaCylinderOn);
        Assert.False(hw.MockState.EtaCylinder2On);
        Assert.False(hw.MockState.EtaCylinder3On);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_RemainsTestingUntilResultCommitCompletes()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            VacTime = 1,
            VacuumLo = 0,
            VacuumHi = 100,
            EnableOpenTest = false,
            EnableVacTest = true
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var commitStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        engine.TestCompletedAsync += async _ =>
        {
            commitStarted.TrySetResult();
            await releaseCommit.Task;
        };

        var run = engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        await commitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(engine.IsTesting);
        Assert.Equal(TestPhase.Finalizing, engine.CurrentSnapshot.Phase);

        releaseCommit.TrySetResult();
        var record = await run;

        Assert.NotNull(record);
        Assert.False(engine.IsTesting);
        Assert.Equal(TestPhase.Completed, engine.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task MonitorLoopAsync_UnhandledSequenceFailureLatchesUntilPowerOff()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 2,
            EnableOpenTest = true,
            EnableVacTest = false,
            RotateVol = 220
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var meter = new ThrowDuringTestElectricMeter();
        var engine = new TestEngine(hw.IO, hw.Pressure, meter, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        int starts = 0;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Phase == TestPhase.StartingStep)
            {
                Interlocked.Increment(ref starts);
                // 进入测试序列后让电表在下一次读取时抛异常
                meter.ThrowNext = true;
            }
            if (snapshot.Phase == TestPhase.Failed)
                failed.TrySetResult();
        };

        engine.StartMonitor();
        try
        {
            await Task.Delay(300);
            engine.RequestStart();
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // 这里要证明的是「失败之后不会再起新一轮」，属于「确认某事没有发生」，
            // 没有可等待的条件事件，只能用时间窗口。取 3 个监控心跳（300ms × 3），
            // 以前写死 750ms 只有 2.5 个心跳，CI 一抖动就可能漏判。
            await Task.Delay(MonitorHeartbeatWindow);
            Assert.Equal(1, starts);
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task HardwareManager_ApplySettings_WithDuplicateOrEmptyPorts_ReportsClearErrors()
    {
        // 回归 P0-9 收尾：端口重名 / 未配置时必须给出明确原因，
        // 而不是让第二个设备抛晦涩的 IO 异常后静默离线；其余设备仍要正常尝试连接。
        await using var hw = CreateOfflineHardwareManager();

        var errors = await hw.ApplySettingsAsync(new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            Com218A = "COM250",   // 与 4I4D 重复
            ComZWD415 = ""         // 未配置
        }, 220);

        Assert.Contains(errors, e => e.Contains("218A") && e.Contains("Duplicate port"));
        Assert.Contains(errors, e => e.Contains("ZWD415") && e.Contains("Port not configured"));
        // 4I4D 独占 COM250，仍会被尝试连接（端口不存在 → 报错）
        Assert.Contains(errors, e => e.StartsWith("IO板卡"));
        Assert.Equal(errors.Count, hw.LastConnectionErrors.Count);
    }

    [Fact]
    public async Task MonitorLoopAsync_PublishesIsWaitingPowerOffUntilCleanerPoweredOff()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1,
            OpenHosize = 50,
            RotateVol = 220,
            EnableOpenTest = true,
            EnableVacTest = false
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var waitingPowerOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clearedPowerOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool sawWaiting = false;
        bool simulatedExternalPower = false;
        engine.SnapshotUpdated += snapshot =>
        {
            if (snapshot.Phase == TestPhase.Completed && !simulatedExternalPower)
            {
                // 测试结束供电已切断；只模拟一次「产品仍带外部电流」场景，验证等待断电提示
                simulatedExternalPower = true;
                hw.MockState.CleanerPoweredOn = true;
            }
            if (snapshot.IsWaitingPowerOff)
            {
                sawWaiting = true;
                waitingPowerOff.TrySetResult();
            }
            else if (sawWaiting && snapshot.Phase == TestPhase.WaitingStart && !snapshot.IsWaitingPowerOff)
            {
                clearedPowerOff.TrySetResult();
            }
        };

        engine.StartMonitor();
        try
        {
            await Task.Delay(300);
            engine.RequestStart();
            await waitingPowerOff.Task.WaitAsync(TimeSpan.FromSeconds(10));
            hw.MockState.CleanerPoweredOn = false;
            await clearedPowerOff.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            hw.MockState.CleanerPoweredOn = false;
            await engine.StopMonitorAsync();
        }
    }

    /// <summary>测试替身：指定通道在指定状态下返回失败（模拟继电器板无应答 / 应答不符）。</summary>
    private sealed class FailingIoController : IIOController
    {
        private readonly IIOController _inner;
        private readonly int _failChannel;
        private readonly bool _failWhenOn;

        public FailingIoController(IIOController inner, int failChannel, bool failWhenOn)
        {
            _inner = inner;
            _failChannel = failChannel;
            _failWhenOn = failWhenOn;
        }

        public bool IsConnected => _inner.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => _inner.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => _inner.DisconnectAsync();
        public Task<bool> SetAllOffAsync(CancellationToken ct = default) => _inner.SetAllOffAsync(ct);
        public Task<bool> SetAllAsync(bool on, CancellationToken ct = default) => _inner.SetAllAsync(on, ct);
        public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default) => _inner.SetBitmaskAsync(bitmask, ct);
        public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default) => _inner.ReadOutputsAsync(ct);
        public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default) => _inner.ReadInputsAsync(ct);
        public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default) => _inner.SetChannelModeAsync(channel, mode, ct);
        public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default) => _inner.ReadChannelModeAsync(channel, ct);
        public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default) => _inner.SetCommTimeoutAsync(seconds, ct);
        public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default) => _inner.SetInputUploadAsync(mode, ct);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
            => channel == _failChannel && on == _failWhenOn
                ? Task.FromResult(false)
                : _inner.SetChannelAsync(channel, on, ct);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenVacuumReadFails_AbortsWithVacuumReason()
    {
        // 回归 P0-7：VB6 的 Read_CONST211 失败时静默返回 0（modCONST218A.bas:55-89），
        // 0 会流入 IEC 计算导致流量/效率/真空度全错并判 NG 写库。
        // 现在读取失败必须中止、不写库，且中止原因要能区分出是真空表。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        bool saved = false;
        var logs = new List<string>();
        var engine = new TestEngine(hw.IO, new FailingPressureMeter(hw.Pressure), hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.LogMessage += m => logs.Add(m);
        engine.TestCompletedAsync += _ => { saved = true; return Task.CompletedTask; };
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);                       // 不得产生记录，更不能出现 TestVacuum=0 的脏数据
        Assert.False(saved);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Contains("Vacuum Read Error", engine.CurrentSnapshot.StepMessage);
        Assert.Contains(logs, m => m.Contains("Vacuum meter read failed"));
    }

    /// <summary>测试替身：真空表读取恒返回 null（模拟无应答 / 响应无法解析）。</summary>
    private sealed class FailingPressureMeter : IPressureMeter
    {
        private readonly IPressureMeter _inner;
        public FailingPressureMeter(IPressureMeter inner) => _inner = inner;

        public bool IsConnected => _inner.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => _inner.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => _inner.DisconnectAsync();
        public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default) => _inner.SwitchUnitAsync(unit, ct);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public Task<double?> ReadPressureAsync(CancellationToken ct = default) => Task.FromResult<double?>(null);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_IgnoresLegacyAmendBinding_UsesUnifiedDefaultProfile()
    {
        // 旧版电压口径：配方里遗留的 Amend3b 绑定不再生效，所有电压统一使用 Default 一套系数。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true, TestVoltage = 220 };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-CAL-BIND",
            EnableOpenTest = true, EnableVacTest = false,
            CalibrationProfileKey = "Amend3b",
            QTime = 1, OpenHosize = 50, RotateVol = 120, NgTime = 1,
            OpenPowerLo = 100, OpenPowerHi = 1000,
            QLo = 10, QHi = 150,
            OpenCurLo = 1, OpenCurHi = 10
        };

        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = CalibrationProfile.DefaultProfileKey, StandardVoltage = 220, KP2 = 1.12 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        Assert.Equal(CalibrationProfile.DefaultProfileKey, snapshot!.CalibrationProfile);
        Assert.Equal(CalibrationSelectionReasons.SingleProfile, snapshot.CalibrationSelection?.SelectionReason);
        Assert.Equal(220, snapshot.TestVoltage);
    }

    [Fact]
    public async Task UpdateConfiguration_WhenUnifiedCalibrationInvalid_FailsClosed()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-CAL-INVALID",
            EnableOpenTest = true, EnableVacTest = false,
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            OpenPowerLo = 100, OpenPowerHi = 1000,
            QLo = 10, QHi = 150,
            OpenCurLo = 1, OpenCurHi = 10
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var ex = Assert.Throws<TestConfigurationException>(() =>
            engine.UpdateConfiguration(
                model, settings,
                new CalibrationProfile { KP2 = 0, StandardVoltage = 220 }));

        Assert.Equal(ConfigErrorCodes.CalibrationCoefficient, ex.Code);
        Assert.Contains(nameof(CalibrationProfile.KP2), ex.Message);
    }

    [Fact]
    public async Task MonitorLoopAsync_UnsafePhaseRemainsLatchedEvenAfterPowerOff()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            EnableOpenTest = true, EnableVacTest = false
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // Fail cylinder channel Y3 OFF (retract) so InitCylindersAsync fails and safety reset also cannot confirm outputs safe
        var io = new FailingIoController(hw.IO, failChannel: 3, failWhenOn: false);
        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var unsafeReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.Unsafe)
                unsafeReached.TrySetResult();
        };

        engine.StartMonitor();
        try
        {
            await Task.Delay(300);
            engine.RequestStart();
            await unsafeReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Simulate powering off the unit; Unsafe must remain latched and not return to WaitingStart
            hw.MockState.CleanerPoweredOn = false;
            // 同上：验证「不会回到 WaitingStart」需要跨过若干次心跳
            await Task.Delay(MonitorHeartbeatWindow);
            Assert.Equal(TestPhase.Unsafe, engine.CurrentSnapshot.Phase);
            Assert.False(engine.CurrentSnapshot.OutputsSafe);
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    /// <summary>
    /// 不依赖本机物理串口的 HardwareManager：自动探测使用空端口枚举 + 永不返回应答的假通道，
    /// 这样配置的 COM250 等测试端口不会被本机真实设备自动纠正。
    /// </summary>
    private static HardwareManager CreateOfflineHardwareManager()
        => new(new SerialDeviceDetector(
            () => Array.Empty<string>(),
            () => new OfflineProbeChannel()));

    private sealed class OfflineProbeChannel : ISerialProbeChannel
    {
        public bool IsOpen => false;

        public Task OpenAsync(
            string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits,
            CancellationToken ct = default)
            => Task.CompletedTask;

        public Task CloseAsync() => Task.CompletedTask;

        public Task<byte[]?> ProbeBytesAsync(
            byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(null);

        public Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

