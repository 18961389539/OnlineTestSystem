using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

public class TestStartGuardTests
{
    private static TestStartContext ValidContext() => new()
    {
        Phase = TestPhase.WaitingStart,
        DevicesConnected = true,
        IsLiveElectricAvailable = true,
        SupplyReady = true,
        Model = new VacuumModelSetting { ModelName = "GUARD-TEST" },
        Amend3a = new CalibrationProfile { ProfileKey = "Amend3a" },
        Amend3b = new CalibrationProfile { ProfileKey = "Amend3b", StandardVoltage = 120 },
        PreviousUnitCleared = true,
        OutputsSafe = true
    };

    [Theory]
    [InlineData(true, false, false, false, false, false, false, false, false, false, false, StartBlockCodes.Testing)]
    [InlineData(false, false, false, false, false, false, false, false, false, false, false, StartBlockCodes.UnsafeOutputs)]
    [InlineData(false, true, true, false, false, false, false, false, false, false, false, StartBlockCodes.ConfigurationBlocked)]
    [InlineData(false, true, false, false, false, false, false, false, false, true, false, StartBlockCodes.PreviousUnitNotCleared)]
    [InlineData(false, true, false, true, false, false, false, false, false, false, false, StartBlockCodes.PhaseNotReady)]
    [InlineData(false, true, false, false, true, false, false, false, false, false, false, StartBlockCodes.DevicesDisconnected)]
    [InlineData(false, true, false, false, false, true, false, false, false, false, false, StartBlockCodes.SupplyNotReady)]
    [InlineData(false, true, false, false, false, false, true, false, false, false, false, StartBlockCodes.RecipeInvalid)]
    [InlineData(false, true, false, false, false, false, false, true, false, false, false, StartBlockCodes.CalibrationInvalid)]
    [InlineData(false, true, false, false, false, false, false, false, true, false, false, StartBlockCodes.SaveFailurePending)]
    [InlineData(false, true, false, false, false, false, false, false, false, false, true, StartBlockCodes.BarcodeInvalid)]
    public void Evaluate_EveryBlockingConditionReturnsExplicitReason(
        bool isTesting,
        bool outputsSafe,
        bool configurationBlocked,
        bool wrongPhase,
        bool devicesDisconnected,
        bool supplyNotReady,
        bool invalidRecipe,
        bool invalidCalibration,
        bool pendingSaveFailure,
        bool previousUnitNotCleared,
        bool invalidBarcode,
        string expectedCode)
    {
        var ctx = ValidContext() with
        {
            IsTesting = isTesting,
            OutputsSafe = outputsSafe,
            ConfigurationBlocked = configurationBlocked,
            Phase = wrongPhase ? TestPhase.Completed : TestPhase.WaitingStart,
            DevicesConnected = !devicesDisconnected,
            SupplyReady = !supplyNotReady,
            Model = invalidRecipe
                ? new VacuumModelSetting { ModelName = string.Empty }
                : new VacuumModelSetting
                {
                    ModelName = "GUARD-TEST",
                    CalibrationProfileKey = invalidCalibration ? "MissingProfile" : string.Empty,
                    UseBarcode = invalidBarcode,
                    BarcodePattern = "^SN[0-9]{4}$"
                },
            BarcodeRequired = invalidBarcode,
            Barcode = invalidBarcode ? "BAD-CODE" : string.Empty,
            HasPendingSaveFailure = pendingSaveFailure,
            PreviousUnitCleared = !previousUnitNotCleared
        };

        var result = new TestStartGuard().Evaluate(ctx);

        Assert.False(result.Allowed);
        Assert.Equal(expectedCode, result.ReasonCode);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void Evaluate_RecipeBarcodePattern_IsEnforced()
    {
        var guard = new TestStartGuard();
        var ctx = ValidContext() with
        {
            BarcodeRequired = true,
            Barcode = "SN1234",
            Model = new VacuumModelSetting
            {
                ModelName = "GUARD-TEST",
                UseBarcode = true,
                BarcodePattern = "^SN[0-9]{4}$"
            }
        };

        Assert.True(guard.Evaluate(ctx).Allowed);
        Assert.Equal(StartBlockCodes.BarcodeInvalid, guard.Evaluate(ctx with { Barcode = "XY999" }).ReasonCode);
    }

    [Theory]
    [InlineData("iloveyou2026", "love", true)]
    [InlineData("ILOVEYOU2026", "love", true)]
    [InlineData("iloveyou2026", "LOVE", true)]
    [InlineData("asdasdhlh", "love", false)]
    [InlineData("", "love", false)]
    [InlineData("iloveyou2026", "", false)]
    public void Evaluate_BarcodeMatchRule_EnforcesContiguousSnippet(
        string barcode, string expectedText, bool allowed)
    {
        var guard = new TestStartGuard();
        var ctx = ValidContext() with
        {
            BarcodeRequired = true,
            Barcode = barcode,
            Model = new VacuumModelSetting
            {
                ModelName = "GUARD-TEST",
                UseBarcode = true,
                BarcodeMatchEnabled = true,
                BarcodeMatchText = expectedText
            }
        };

        var result = guard.Evaluate(ctx);
        Assert.Equal(allowed, result.Allowed);
        if (!allowed) Assert.Equal(StartBlockCodes.BarcodeMatchInvalid, result.ReasonCode);
    }

    [Fact]
    public void Evaluate_BarcodeMatchRule_Disabled_DoesNotRestrictSn()
    {
        var ctx = ValidContext() with
        {
            BarcodeRequired = true,
            Barcode = "asdasdhlh",
            Model = new VacuumModelSetting
            {
                ModelName = "GUARD-TEST",
                UseBarcode = true,
                BarcodeMatchEnabled = false,
                BarcodeMatchText = "love"
            }
        };

        Assert.True(new TestStartGuard().Evaluate(ctx).Allowed);
    }

    [Fact]
    public void Evaluate_BarcodeMatchRule_AndRegex_BothMustPass()
    {
        var guard = new TestStartGuard();
        var ctx = ValidContext() with
        {
            BarcodeRequired = true,
            Model = new VacuumModelSetting
            {
                ModelName = "GUARD-TEST",
                UseBarcode = true,
                BarcodeMatchEnabled = true,
                BarcodeMatchText = "love",
                BarcodePattern = "^SN[0-9a-z]+$"
            }
        };

        // 子串通过但正则不通过
        Assert.Equal(StartBlockCodes.BarcodeInvalid,
            guard.Evaluate(ctx with { Barcode = "XXiloveyou2026" }).ReasonCode);

        // 正则通过但子串不通过
        Assert.Equal(StartBlockCodes.BarcodeMatchInvalid,
            guard.Evaluate(ctx with { Barcode = "SN20260001" }).ReasonCode);

        // 两者都通过
        Assert.True(guard.Evaluate(ctx with { Barcode = "SN2026love01" }).Allowed);
    }

    [Fact]
    public void Validator_RejectsInvalidResetThresholds()
    {
        var settings = new AppRuntimeSettings();
        var model = new VacuumModelSetting
        {
            ModelName = "GUARD-TEST",
            PowerOffResetCurrentA = -0.1,
            StartCurrentHoldMs = 250
        };

        Assert.Throws<TestConfigurationException>(() =>
            TestConfigurationValidator.Validate(model, settings, new CalibrationProfile(), new CalibrationProfile()));
    }

    [Fact]
    public async Task RequestStart_20RapidClicks_ExecutesExactlyOneTest()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "RAPID-CLICK",
            QTime = 1,
            EnableOpenTest = true,
            EnableVacTest = false,
            RotateVol = 220
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        int starts = 0;
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        engine.SnapshotUpdated += snap =>
        {
            if (snap.Phase == TestPhase.StartingStep)
            {
                Interlocked.Increment(ref starts);
                firstStarted.TrySetResult();
            }
        };
        engine.StartMonitor();
        try
        {
            await Task.Delay(300);
            for (int i = 0; i < 20; i++) engine.RequestStart();

            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(900);
            Assert.Equal(1, Volatile.Read(ref starts));
        }
        finally
        {
            await engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task RequestStart_BeforePreviousUnitReset_DeniesWithExplicitReason()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            ModelName = "RESET-GUARD",
            QTime = 1,
            EnableOpenTest = true,
            EnableVacTest = false,
            RotateVol = 220,
            PowerOffResetCurrentA = 0.05,
            StartCurrentHoldMs = 250
        };
        await hw.ApplySettingsAsync(settings, model.RotateVol);

        int starts = 0;
        bool poweredOnAfterTest = false;
        var waitingPowerOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returnedToWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        engine.SnapshotUpdated += snap =>
        {
            if (snap.Phase == TestPhase.StartingStep) Interlocked.Increment(ref starts);
            if (snap.IsWaitingPowerOff) waitingPowerOff.TrySetResult();
            // 只在首次完成时模拟外部残余电流；后续心跳不得反复上电覆盖断电动作
            if (snap.Phase == TestPhase.Completed && !poweredOnAfterTest)
            {
                poweredOnAfterTest = true;
                hw.MockState.CleanerPoweredOn = true;
            }
            if (waitingPowerOff.Task.IsCompleted && snap.Phase == TestPhase.WaitingStart
                && !snap.IsWaitingPowerOff)
                returnedToWaiting.TrySetResult();
        };
        engine.StartMonitor();
        try
        {
            await Task.Delay(300);
            engine.RequestStart();
            await waitingPowerOff.Task.WaitAsync(TimeSpan.FromSeconds(10));

            engine.RequestStart();
            Assert.Equal(StartBlockCodes.PreviousUnitNotCleared, engine.CurrentSnapshot.StartBlockReasonCode);
            Assert.False(string.IsNullOrWhiteSpace(engine.CurrentSnapshot.StartBlockReason));
            Assert.Equal(1, Volatile.Read(ref starts));

            hw.MockState.CleanerPoweredOn = false;
            await returnedToWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            hw.MockState.CleanerPoweredOn = false;
            await engine.StopMonitorAsync();
        }
    }
}
