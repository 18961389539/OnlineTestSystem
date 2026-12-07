using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

public class TestEngineMockTests
{
    [Fact]
    public async Task MonitorLoopAsync_WhenElectricReadingSucceeds_PublishesReadTimestamp()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        await hw.ApplySettingsAsync(settings, 220);

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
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

        var engine = new TestEngine(hw.IO, hw.Pressure, new UnavailableElectricMeter(), hw.TempHumi);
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

        var engine = new TestEngine(hw.IO, hw.Pressure, new ThrowingElectricMeter(), hw.TempHumi);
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
    public async Task RunSingleTestSequenceAsync_WithMockHardware_CompletesOkAndLightsGreen()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true
        };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-MOCK",
            // 测试项开关与真空口径自 v2 起随配方走（TestEngine 从 _model 读取）
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableVacTest = true,
            // 英文版 VB6 基准：真空度 = max(3 次采样) / 3（frmMain.frm:2999-3001）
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
            UnitIsLiterPerSec = true,
            NgTime = 1
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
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
        Assert.True(record.TestOpenPower > 0);
        Assert.True(record.TestQ > 0);
        Assert.True(record.TestP2 > 0);
        Assert.True(record.TestVacuum > 0);
        // 锁定 VB6 口径：全闭真空度 Mock 原始值约 16.8 kPa，除 3 后应落在 5.2~6.1
        // 若误用原始最大值则会是 16.4~17.2，此断言可拦截口径回退
        Assert.InRange(record.TestVacuum, 5.2, 6.1);
        Assert.True(hw.MockState.GreenLightOn);
        Assert.False(hw.MockState.RedLightOn);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WithNoEnabledSteps_FailsWithoutTurningOnGreenLight()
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

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Equal(JudgementStatus.NotTested, engine.CurrentSnapshot.OverallStatus);
        Assert.Contains("No test steps", engine.CurrentSnapshot.StepMessage);
        Assert.False(hw.MockState.GreenLightOn);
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

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // 关闭兼容开关后取 3 次采样最大值本身（德语版口径）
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
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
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
        await using var hw = new HardwareManager();
        hw.MockState.CurrentUnit = PressureUnit.InH2O;

        var mockErrors = await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);
        Assert.Empty(mockErrors);
        Assert.Equal(PressureUnit.KPa, hw.MockState.CurrentUnit);

        var realErrors = await hw.ApplySettingsAsync(new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            Com218A = "COM251",
            Com871XC = "COM252"
        }, 220);
        Assert.Equal(3, realErrors.Count);
        Assert.Equal(3, hw.LastConnectionErrors.Count);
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
        hw.MockState.CleanerPoweredOn = false;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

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

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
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
        Assert.True(hw.MockState.Channel1Closed);
        Assert.False(hw.MockState.Channel2Closed);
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
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi)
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
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        // 初始化气缸用 ch2=OFF 能成功；全开项要置 ch2=ON，这里让它失败
        var io = new FailingIoController(hw.IO, failChannel: 2, failWhenOn: true);

        bool saved = false;
        var logs = new List<string>();
        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi);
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
        Assert.Contains(logs, m => m.Contains("继电器通道 2"));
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

        // 初始化就要置 ch1=ON，让它失败 → 测试不得开始
        var io = new FailingIoController(hw.IO, failChannel: 1, failWhenOn: true);

        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, engine.CurrentSnapshot.Phase);
        Assert.Contains("Cylinder Init Error", engine.CurrentSnapshot.StepMessage);
    }

    [Fact]
    public async Task HardwareManager_ApplySettings_WithDuplicateOrEmptyPorts_ReportsClearErrors()
    {
        // 回归 P0-9 收尾：端口重名 / 未配置时必须给出明确原因，
        // 而不是让第二个设备抛晦涩的 IO 异常后静默离线；其余设备仍要正常尝试连接。
        await using var hw = new HardwareManager();

        var errors = await hw.ApplySettingsAsync(new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            Com218A = "COM250",   // 与 4I4D 重复
            Com871XC = ""         // 未配置
        }, 220);

        Assert.Contains(errors, e => e.Contains("218A") && e.Contains("端口重复"));
        Assert.Contains(errors, e => e.Contains("871XC") && e.Contains("端口未配置"));
        // 4I4D 独占 COM250，仍会被尝试连接（端口不存在 → 报错）
        Assert.Contains(errors, e => e.StartsWith("4I4D"));
        Assert.Equal(errors.Count, hw.LastConnectionErrors.Count);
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
        var engine = new TestEngine(hw.IO, new FailingPressureMeter(hw.Pressure), hw.Electric, hw.TempHumi);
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
        Assert.Contains(logs, m => m.Contains("真空表读取失败"));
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
    public async Task RunSingleTestSequenceAsync_WhenRecipeBindsAmend3b_UsesItEvenAtHighVoltage()
    {
        // 配方显式绑定标定档后不得再按实测电压自动切换：
        // Amend3a/Amend3b 是两套夹具修正系数，同一机型换个电压档位就悄悄换一套，结果会整体漂移。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-CAL-BIND",
            EnableOpenTest = true, EnableVacTest = false,
            CalibrationProfileKey = "Amend3b",
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            OpenPowerLo = 100, OpenPowerHi = 1000,
            QLo = 10, QHi = 150,
            OpenCurLo = 1, OpenCurHi = 10
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.NotNull(snapshot);
        // 220 V > 150 V：自动选档会落到 Amend3a，绑定后必须仍是 Amend3b
        Assert.Equal("Amend3b", snapshot!.CalibrationProfile);
    }

    [Fact]
    public async Task RunSingleTestSequenceAsync_WhenRecipeBindsMissingCalibration_WarnsAndFallsBack()
    {
        // 档位被删/改名后配方里留了个不存在的档名：不能静默按自动选档继续而不留痕，
        // 否则现场只会看到「系数变了」，查不到是配置笔误。
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "TEST-CAL-MISSING",
            EnableOpenTest = true, EnableVacTest = false,
            CalibrationProfileKey = "Amend3x",
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            OpenPowerLo = 100, OpenPowerHi = 1000,
            QLo = 10, QHi = 150,
            OpenCurLo = 1, OpenCurHi = 10
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var logs = new List<string>();
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.LogMessage += m => logs.Add(m);
        engine.UpdateConfiguration(
            model, settings,
            new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 },
            new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 });

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // 回落自动选档：220 V > 150 V → Amend3a
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        Assert.Equal("Amend3a", snapshot?.CalibrationProfile);
        Assert.Contains(logs, m => m.Contains("Amend3x") && m.Contains("falling back"));
    }
}
