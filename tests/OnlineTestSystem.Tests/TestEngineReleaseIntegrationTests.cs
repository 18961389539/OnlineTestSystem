using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 引擎端到端放行门禁测试：验证绿灯、PLC 放行信号、MES 合格上传统一受
/// <see cref="IProductReleasePolicy"/> 约束，并且在条码确认/保存/断电确认之前绝不放行。
/// </summary>
public class TestEngineReleaseIntegrationTests
{
    [Fact]
    public async Task FormalOk_SavedNormal_LightsGreenOnlyAfterSave_AndDrivesPlcAndMesOnce()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        var ioMap = IoChannelMapping.Default;

        bool greenDuringSaveCallback = true;
        bool yellowDuringSaveCallback = false;
        bool sawGreenWhileRunning = false;
        bool sawYellowWhileRunning = false;
        bool sawYellowOffWhileRunning = false;
        var plc = new RecordingPlcRelease();
        var mes = new RecordingMesUpload();
        gate.PlcReleaseSignal = plc;
        gate.MesQualifiedUpload = mes;

        gate.SnapshotUpdated += s =>
        {
            if (s.Phase is TestPhase.StartingStep or TestPhase.WaitingStabilize or TestPhase.Sampling
                or TestPhase.SwitchingStep or TestPhase.Finalizing)
            {
                if (rig.Hw.MockState.IsOutputOn(ioMap.GreenLight))
                    sawGreenWhileRunning = true;
            }

            // StartingStep 的首个快照在开测初始化（点亮黄灯）之前发布，从稳压阶段起必须始终黄灯亮。
            if (s.Phase is TestPhase.WaitingStabilize or TestPhase.Sampling
                or TestPhase.SwitchingStep or TestPhase.Finalizing)
            {
                if (rig.Hw.MockState.YellowLightOn)
                    sawYellowWhileRunning = true;
                else
                    sawYellowOffWhileRunning = true;
            }
        };

        gate.TestCompletedAsync += record =>
        {
            // 此刻数据库保存回调正在执行：绿灯绝不能已经亮起，测试尚未放行前黄灯保持亮。
            greenDuringSaveCallback = rig.Hw.MockState.GreenLightOn;
            yellowDuringSaveCallback = rig.Hw.MockState.YellowLightOn;
            return Task.CompletedTask; // 无 GetRecordSaveStatus 覆盖时视为回调持久化成功
        };

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue);
        Assert.False(greenDuringSaveCallback);
        Assert.False(sawGreenWhileRunning);
        Assert.True(yellowDuringSaveCallback);
        Assert.True(sawYellowWhileRunning);
        Assert.False(sawYellowOffWhileRunning);
        Assert.True(rig.Hw.MockState.GreenLightOn);
        Assert.False(rig.Hw.MockState.RedLightOn);
        Assert.False(rig.Hw.MockState.YellowLightOn);

        // 四维快照：测量 OK、有效、已保存、允许放行。
        var snap = gate.CurrentSnapshot;
        Assert.Equal(JudgementStatus.Ok, snap.OverallStatus);
        Assert.Equal(TestValidity.Valid, snap.TestValidity);
        Assert.Equal(DataSaveStatus.Saved, snap.SaveStatus);
        Assert.Equal(ReleaseDecision.Allowed, snap.ReleaseDecision);

        Assert.Contains(true, plc.Writes);
        Assert.True(plc.LastReleaseState);
        Assert.Equal(1, mes.UploadCount);
    }

    [Fact]
    public async Task CancelledTest_TurnsYellowLightOffWithOtherLights()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.WaitingStabilize)
                running.TrySetResult();
        };

        using var cts = new CancellationTokenSource();
        rig.Hw.MockState.CleanerPoweredOn = true;
        var run = gate.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            cts.Token);

        await running.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(rig.Hw.MockState.YellowLightOn);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.False(rig.Hw.MockState.RedLightOn);

        cts.Cancel();
        var record = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(record);
        Assert.Equal(TestPhase.Failed, gate.CurrentSnapshot.Phase);
        Assert.False(rig.Hw.MockState.YellowLightOn);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.False(rig.Hw.MockState.RedLightOn);
    }

    [Fact]
    public async Task DatabaseWriteFailure_MeasuredOk_StaysUnreleasedOnGreenPlcAndMes()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        var plc = new RecordingPlcRelease();
        var mes = new RecordingMesUpload();
        gate.PlcReleaseSignal = plc;
        gate.MesQualifiedUpload = mes;

        DataSaveStatus reported = DataSaveStatus.Pending;
        gate.GetRecordSaveStatus = _ => reported;
        gate.TestCompletedAsync += _ =>
        {
            // 模拟 MainViewModel：保存失败不抛异常，只把数据保存维度置为 Failed。
            reported = DataSaveStatus.Failed;
            return Task.CompletedTask;
        };

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue); // 测量合格 ≠ 放行
        Assert.Equal(ReleaseDecision.Forbidden, gate.CurrentReleaseDecision);
        Assert.Equal(ReleaseReasonCodes.SaveFailed, gate.CurrentReleaseReasonCode);
        Assert.Equal(DataSaveStatus.Failed, gate.CurrentSnapshot.SaveStatus);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.True(rig.Hw.MockState.IsOutputOn(IoChannelMapping.Default.YellowLight)); // 黄灯提示测量 OK 但未放行
        Assert.DoesNotContain(true, plc.Writes);
        Assert.False(plc.LastReleaseState);
        Assert.Equal(0, mes.UploadCount);
    }

    [Fact]
    public async Task PersistenceCallbackThrows_DoesNotLightGreen()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        gate.TestCompletedAsync += _ => throw new IOException("synthetic db failure");

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.Equal(DataSaveStatus.Failed, gate.CurrentSnapshot.SaveStatus);
        Assert.Equal(ReleaseDecision.Forbidden, gate.CurrentSnapshot.ReleaseDecision);
        Assert.False(rig.Hw.MockState.GreenLightOn);
    }

    [Fact]
    public async Task BarcodeCancelled_DoesNotSaveOrRelease_AndPreservesMeasuredJudgementInSnapshot()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        var plc = new RecordingPlcRelease();
        var mes = new RecordingMesUpload();
        gate.PlcReleaseSignal = plc;
        gate.MesQualifiedUpload = mes;

        bool savedCallbackCalled = false;
        gate.IsUseBarcodeEnabled = () => true;
        gate.GetCurrentBarcode = () => string.Empty;
        gate.RequestBarcodeAsync += () => Task.FromResult<string?>(null); // 操作员取消条码弹窗
        gate.TestCompletedAsync += _ =>
        {
            savedCallbackCalled = true;
            return Task.CompletedTask;
        };

        var record = await rig.RunAsync();

        Assert.Null(record);
        Assert.False(savedCallbackCalled);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.DoesNotContain(true, plc.Writes);
        Assert.Equal(0, mes.UploadCount);

        // 四个维度互不混淆：测量判了 OK，但测试无效、未保存、禁止放行。
        Assert.Equal(JudgementStatus.Ok, gate.CurrentOutcome.Measurement);
        Assert.True(gate.CurrentOutcome.BarcodeCancelled);
        Assert.Equal(TestValidity.Invalid, gate.CurrentSnapshot.TestValidity);
        Assert.Equal(DataSaveStatus.Pending, gate.CurrentSnapshot.SaveStatus);
        Assert.Equal(ReleaseDecision.Forbidden, gate.CurrentSnapshot.ReleaseDecision);
        Assert.Equal(TestPhase.Failed, gate.CurrentSnapshot.Phase);
    }

    [Fact]
    public async Task UnconfirmedPrestartBarcode_PromptsConfirmation_CancelBlocksRelease_ConfirmAllowsRelease()
    {
        // 输入了条码文本但未确认：引擎弹出确认，取消则不放行；确认后（且保存成功）才放行。
        await using var cancelledRig = await ReleaseRig.CreateAsync();
        cancelledRig.Engine.IsUseBarcodeEnabled = () => true;
        cancelledRig.Engine.GetCurrentBarcode = () => "SN-TYPED";
        cancelledRig.Engine.IsBarcodeConfirmed = () => false;
        cancelledRig.Engine.RequestBarcodeAsync += () => Task.FromResult<string?>(null);
        cancelledRig.Engine.TestCompletedAsync += _ => Task.CompletedTask;

        var cancelled = await cancelledRig.RunAsync();
        Assert.Null(cancelled);
        Assert.False(cancelledRig.Hw.MockState.GreenLightOn);

        await using var confirmedRig = await ReleaseRig.CreateAsync();
        confirmedRig.Engine.IsUseBarcodeEnabled = () => true;
        confirmedRig.Engine.GetCurrentBarcode = () => "SN-TYPED";
        confirmedRig.Engine.IsBarcodeConfirmed = () => false;
        confirmedRig.Engine.RequestBarcodeAsync += () => Task.FromResult<string?>("SN-CONFIRMED");
        confirmedRig.Engine.TestCompletedAsync += _ => Task.CompletedTask;

        var confirmed = await confirmedRig.RunAsync();
        Assert.NotNull(confirmed);
        Assert.Equal("SN-CONFIRMED", confirmed.Sn);
        Assert.True(confirmedRig.Hw.MockState.GreenLightOn);
        Assert.Equal(ReleaseDecision.Allowed, confirmedRig.Engine.CurrentReleaseDecision);
    }

    [Fact]
    public async Task SupplyTurnOffFails_OkSaved_DeviceOutputUnknown_ForbidsReleaseAndLatchesUnsafe()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        var failingAc = new FailingTurnOffAcSource(rig.Hw.AcPowerSource);

        // 用包装后的电源重建引擎，模拟测试结束输出关不断。
        await using var engine = new TestEngine(
            rig.Hw.IO, rig.Hw.Pressure, rig.Hw.Electric, rig.Hw.TempHumi,
            rig.Hw.PowerSupply, failingAc)
        {
            OutputShutdownTimeout = TimeSpan.FromSeconds(1)
        };
        engine.UpdateConfiguration(rig.Model, rig.FormalSettings, rig.CalibA, rig.CalibB);
        engine.SnapshotUpdated += s =>
        {
            if (s.Phase == TestPhase.WaitingStabilize)
                failingAc.FailTurnOff = true; // 上电与容差检查已完成，只拦测试结束关断
        };

        var plc = new RecordingPlcRelease();
        var mes = new RecordingMesUpload();
        engine.PlcReleaseSignal = plc;
        engine.MesQualifiedUpload = mes;
        engine.TestCompletedAsync += _ => Task.CompletedTask; // 记录成功保存

        rig.Hw.MockState.CleanerPoweredOn = true;
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50), new EnvironmentReading(20, 60, 101.3), CancellationToken.None);

        Assert.NotNull(record); // 测量数据保留并可落库
        Assert.Equal(JudgementStatus.Ok, engine.CurrentSnapshot.OverallStatus);
        Assert.Equal(DataSaveStatus.Saved, engine.CurrentSnapshot.SaveStatus);
        Assert.Equal(ReleaseDeviceStatus.OutputUnknown, engine.CurrentSnapshot.DeviceStatus);
        Assert.Equal(ReleaseDecision.Forbidden, engine.CurrentSnapshot.ReleaseDecision);
        Assert.False(engine.CurrentSnapshot.OutputsSafe);
        Assert.Equal(TestPhase.Unsafe, engine.CurrentSnapshot.Phase);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.DoesNotContain(true, plc.Writes);
        Assert.Equal(0, mes.UploadCount);
    }

    [Theory]
    [InlineData(false, ReleaseDecision.Forbidden)]
    [InlineData(true, ReleaseDecision.Allowed)]
    public async Task ExpiredCalibration_RespectsAllowExpiredCalibrationFlag(bool allowExpired, ReleaseDecision expected)
    {
        await using var rig = await ReleaseRig.CreateAsync(c => c.ValidUntil = DateTime.Today.AddDays(-2));
        rig.Engine.AllowExpiredCalibration = allowExpired;
        rig.Engine.TestCompletedAsync += _ => Task.CompletedTask;

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.Equal("OK", record.TestValue);
        Assert.Equal(expected, rig.Engine.CurrentSnapshot.ReleaseDecision);
        Assert.Equal(expected == ReleaseDecision.Allowed, rig.Hw.MockState.GreenLightOn);
    }

    [Fact]
    public async Task MockRun_WronglyReportedSaved_StillForbiddenBySimulationGate()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        // 把引擎标为模拟模式，即使上游错误报告已保存，也不得放行。
        rig.Engine.IsSimulationMode = () => true;
        rig.Engine.GetRecordSaveStatus = _ => DataSaveStatus.Saved;
        rig.Engine.TestCompletedAsync += _ => Task.CompletedTask;

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.True(rig.Engine.CurrentOutcome.IsSimulation);
        Assert.Equal(ReleaseDecision.Forbidden, rig.Engine.CurrentReleaseDecision);
        Assert.False(rig.Hw.MockState.GreenLightOn);
    }

    [Fact]
    public async Task RetrySaveAfterFailure_ReevaluatesPolicy_ReleasesOnce_MesDeduplicated()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        var plc = new RecordingPlcRelease();
        var mes = new RecordingMesUpload();
        gate.PlcReleaseSignal = plc;
        gate.MesQualifiedUpload = mes;

        DataSaveStatus save = DataSaveStatus.Failed;
        gate.GetRecordSaveStatus = _ => save;
        gate.TestCompletedAsync += _ => Task.CompletedTask;

        await rig.RunAsync();
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.Equal(ReleaseDecision.Forbidden, gate.CurrentReleaseDecision);
        Assert.Equal(0, mes.UploadCount);

        // 手动补存成功 → 重新评估 → 正式放行。
        save = DataSaveStatus.Saved;
        var decision = await gate.ReevaluateCurrentReleaseAsync();
        Assert.Equal(ReleaseDecision.Allowed, decision);
        Assert.True(rig.Hw.MockState.GreenLightOn);
        Assert.True(plc.LastReleaseState);
        Assert.Equal(1, mes.UploadCount);

        // 重复状态刷新不重复上传 MES 合格结果。
        await gate.ReevaluateCurrentReleaseAsync();
        Assert.Equal(1, mes.UploadCount);
    }

    [Fact]
    public async Task PlcReleaseWriteFails_RevokesAllowed_GreenStaysOffAndNoMesUpload()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        var gate = rig.Engine;
        gate.PlcReleaseSignal = new RecordingPlcRelease { FailOnTrue = true };
        var mes = new RecordingMesUpload();
        gate.MesQualifiedUpload = mes;
        gate.TestCompletedAsync += _ => Task.CompletedTask;

        await rig.RunAsync();

        Assert.Equal(ReleaseDecision.Forbidden, gate.CurrentReleaseDecision);
        Assert.Equal(ReleaseReasonCodes.ReleaseOutputFailed, gate.CurrentReleaseReasonCode);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.NotNull(gate.CurrentOutcomeRecord);
        Assert.Equal(0, mes.UploadCount);
    }

    [Fact]
    public async Task Ng_SavedNormal_RedIndicatesNg_GreenAndPlcAndMesNeverRelease()
    {
        await using var rig = await ReleaseRig.CreateAsync();
        rig.Model.GetStepLimit(TestSteps.Vac).VacHi = 0.01; // Mock 全闭真空约 5.6 -> 必 NG
        rig.Engine.TestCompletedAsync += _ => Task.CompletedTask;
        // 判定项 NG 会停机等待人工确认；本用例验证最终 NG 的放行收口，收到停机即按「结束判 NG」确认。
        bool sawNgHold = false;
        rig.Engine.SnapshotUpdated += s =>
        {
            if (s.Phase != TestPhase.WaitingNgConfirm) return;
            sawNgHold = true;
            Assert.False(s.CanContinueAfterNgHold); // 唯一步骤已 NG，无剩余步骤可继续
            rig.Engine.EndTestAsNgAfterHold();
        };

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.True(sawNgHold, "NG must stop and wait for manual confirmation before finalizing");
        Assert.Equal("NG", record.TestValue);
        Assert.Equal(ReleaseDecision.Forbidden, rig.Engine.CurrentSnapshot.ReleaseDecision);
        Assert.Equal(TestValidity.Valid, rig.Engine.CurrentSnapshot.TestValidity); // NG 的测试本身仍有效
        Assert.Equal(DataSaveStatus.Saved, rig.Engine.CurrentSnapshot.SaveStatus);
        Assert.False(rig.Hw.MockState.GreenLightOn);
        Assert.True(rig.Hw.MockState.RedLightOn);
    }

    [Fact]
    public async Task Eta3Step_NeverLightsGreenBeforeWholeTestRelease()
    {
        await using var rig = await ReleaseRig.CreateAsync(modelCustomizer: m =>
        {
            m.EnableOpenTest = false;
            m.EnableEta3Test = true;
            m.EnableVacTest = true;
            m.EtaTime3 = 1;
            m.EnsureStepLimits();
        });
        var gate = rig.Engine;
        bool greenDuringEta3 = false;
        gate.SnapshotUpdated += s =>
        {
            if (s.Phase != TestPhase.Completed && rig.Hw.MockState.GreenLightOn)
                greenDuringEta3 = true;
        };
        gate.TestCompletedAsync += _ =>
        {
            if (rig.Hw.MockState.GreenLightOn) greenDuringEta3 = true;
            return Task.CompletedTask;
        };

        var record = await rig.RunAsync();

        Assert.NotNull(record);
        Assert.False(greenDuringEta3);
        Assert.True(rig.Hw.MockState.GreenLightOn); // 全部完成且保存成功后才亮
    }

    private sealed class ReleaseRig : IAsyncDisposable
    {
        public required HardwareManager Hw { get; init; }
        public required TestEngine Engine { get; init; }
        public required VacuumModelSetting Model { get; init; }
        public required AppRuntimeSettings FormalSettings { get; init; }
        public required CalibrationProfile CalibA { get; init; }
        public required CalibrationProfile CalibB { get; init; }

        public static async Task<ReleaseRig> CreateAsync(
            Action<CalibrationProfile>? calibCustomizer = null,
            Action<VacuumModelSetting>? modelCustomizer = null)
        {
            var hw = new HardwareManager();
            // 物理层接 Mock 设备以便离线跑序列；引擎配置 UseMockHardware=false 表示「正式生产模式」。
            await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);

            var model = new VacuumModelSetting
            {
                ModelName = "RELEASE-TEST",
                EnableOpenTest = false,
                EnableEta1Test = false,
                EnableEta2Test = false,
                EnableEta3Test = false,
                EnableVacTest = true,
                VacTime = 1,
                RotateVol = 220,
                OpenHosize = 50,
                PHosize = 19,
                OpenPowerLo = 0, OpenPowerHi = 5000,
                OpenCurLo = 0, OpenCurHi = 50,
                QLo = 0, QHi = 1000,
                VacuumLo = 0, VacuumHi = 100,
                P2Lo = 0, P2Hi = 5000,
                EfficLo = 0, EfficHi = 100,
                NgTime = 1
            };
            modelCustomizer?.Invoke(model);
            model.EnsureStepLimits();
            // 默认把所有分步限值放宽到 Mock 必定 OK，避免新增判定项造成非预期 NG。
            foreach (var limit in model.StepLimits)
            {
                limit.PowerLo = 0; limit.PowerHi = 1e6;
                limit.CurLo = 0; limit.CurHi = 1e3;
                limit.QLo = 0; limit.QHi = 1e5;
                limit.VacLo = 0; limit.VacHi = 1e3;
                limit.P2Lo = 0; limit.P2Hi = 1e6;
                limit.EfficLo = 0; limit.EfficHi = 1e6;
            }

            var formalSettings = new AppRuntimeSettings
            {
                UseMockHardware = false,
            };
            var calA = new CalibrationProfile { ProfileKey = "Amend3a", StandardVoltage = 220 };
            var calB = new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 };
            calibCustomizer?.Invoke(calA);

            var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            engine.UpdateConfiguration(model, formalSettings, calA, calB);

            return new ReleaseRig
            {
                Hw = hw,
                Engine = engine,
                Model = model,
                FormalSettings = formalSettings,
                CalibA = calA,
                CalibB = calB
            };
        }

        public Task<TestRecord?> RunAsync()
        {
            Hw.MockState.CleanerPoweredOn = true;
            return Engine.RunSingleTestSequenceAsync(
                new ElectricReading(220, 3.45, 690, 50),
                new EnvironmentReading(20, 60, 101.3),
                CancellationToken.None);
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.DisposeAsync();
            await Hw.DisposeAsync();
        }
    }

    private sealed class RecordingPlcRelease : IPlcReleaseSignal
    {
        private readonly List<bool> _writes = new();
        public bool FailOnTrue { get; init; }
        public bool LastReleaseState { get; private set; }
        public IReadOnlyList<bool> Writes { get { lock (_writes) return _writes.ToArray(); } }

        public Task<bool> SetReleaseAsync(bool releaseAllowed, CancellationToken ct = default)
        {
            lock (_writes)
            {
                _writes.Add(releaseAllowed);
                LastReleaseState = releaseAllowed && !FailOnTrue;
            }
            return Task.FromResult(!(releaseAllowed && FailOnTrue));
        }
    }

    private sealed class RecordingMesUpload : IMesQualifiedUpload
    {
        private int _count;
        public int UploadCount => Volatile.Read(ref _count);
        public Task UploadQualifiedAsync(TestRecord record, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingTurnOffAcSource(IAcPowerSource inner) : IAcPowerSource
    {
        public volatile bool FailTurnOff;
        public bool IsConnected => inner.IsConnected;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => inner.ConnectAsync(portName, ct);
        public Task DisconnectAsync() => inner.DisconnectAsync();
        public Task<AcPowerReading?> ReadAsync(CancellationToken ct = default) => inner.ReadAsync(ct);
        public Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default) => inner.SetFrequencyAsync(hertz, ct);
        public Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default) => inner.SetVoltageAsync(volts, ct);
        public Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default) => inner.SetHighRangeVoltageAsync(volts, ct);
        public Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default) => inner.SetMaxCurrentAsync(amps, ct);
        public Task<bool> ClearFaultAsync(CancellationToken ct = default) => inner.ClearFaultAsync(ct);
        public Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default) => inner.ReadSerialNumberAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();

        public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
            => !on && FailTurnOff ? Task.FromResult(false) : inner.SetOutputAsync(on, ct);
    }
}
