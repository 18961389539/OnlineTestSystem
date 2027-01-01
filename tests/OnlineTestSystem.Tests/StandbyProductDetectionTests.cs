using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 待机产品接入检测自动开测（全局开关 EnableStandbyProductDetection，默认关闭）：
/// 待机按配方有效供电类型闭合对应继电器并开启程控电源输出；
/// ZWD415 电流连续达到阈值/时间后走统一启动入口自动开测；
/// 测试结束保持待机供电，必须等电流低于阈值（拔出复位）后再上升才会自动开下一台；
/// 配方切换/关闭开关立即先断旧路再切换/断开，急停切断、复位自动恢复待机。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class StandbyProductDetectionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task DisabledByDefault_DoesNotCloseSupplyRelayOrPowerOn()
    {
        await using var rig = await Rig.CreateAsync(enableStandby: false, PowerSupplyType.Ac);
        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(1000);

            Assert.False(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply));
            Assert.False(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.DcSupply));
            Assert.False(rig.Hw.MockState.AcOutputOn);
            Assert.False(rig.Hw.MockState.PowerSupplyOutputOn);
            Assert.False(rig.Engine.IsTesting);
            Assert.Equal(TestPhase.WaitingStart, rig.Engine.CurrentSnapshot.Phase);
        }
        finally
        {
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task AcRecipe_EntersStandby_ClosesAcRelayOnly_AndAutoStartsAfterBarcodeAndProductDetection()
    {
        await using var rig = await Rig.CreateAsync(enableStandby: true, PowerSupplyType.Ac);
        string barcode = string.Empty;
        bool confirmed = false;
        rig.Engine.IsUseBarcodeEnabled = () => true;
        rig.Engine.GetCurrentBarcode = () => barcode;
        rig.Engine.IsBarcodeConfirmed = () => confirmed;

        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);

            await WaitUntilAsync(
                () => rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply)
                      && rig.Hw.MockState.AcOutputOn,
                "standby must close the AC supply relay and turn the AC source output on");

            Assert.False(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.DcSupply));
            Assert.False(rig.Hw.MockState.PowerSupplyOutputOn);

            // 条码未确认：即使模拟电表已有电流，也不能自动开测。
            await Task.Delay(700);
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            // 扫码确认后等待电流稳定时间，自动走统一启动入口开测。
            barcode = "SN-001";
            confirmed = true;
            await WaitUntilAsync(() => rig.Starts >= 1,
                "confirming a valid barcode must let standby detection auto-start the test");
            await WaitUntilAsync(() => rig.Engine.CurrentSnapshot.Phase == TestPhase.Completed,
                "the auto-started test must complete normally");

            // 启用待机检测：测试结束保持待机供电（源输出 ON + 交流继电器闭合），设备状态按待机供电确认判为正常。
            Assert.True(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply));
            Assert.True(rig.Hw.MockState.AcOutputOn);
            Assert.False(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.DcSupply));
            Assert.Equal(ReleaseDeviceStatus.Normal, rig.Engine.CurrentOutcome.DeviceStatus);
            Assert.True(rig.Engine.CurrentSnapshot.IsWaitingPowerOff);

            // 同一台仍带电（电流高于阈值）：不能立刻重复自动开测。
            await Task.Delay(700);
            Assert.Equal(1, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            // 模拟拔出：电流降到阈值以下，等待断电复位回到等待启动。
            rig.Hw.MockState.CleanerPoweredOn = false;
            await WaitUntilAsync(() => rig.Engine.CurrentSnapshot.Phase == TestPhase.WaitingStart,
                "removing the product must clear the power-off reset wait and return to WaitingStart");
            barcode = "SN-002";
            confirmed = true;

            // 模拟插入下一台：电流重新高于阈值，自动开测第二台（测完条码已由宿主清除并重新扫码）。
            rig.Hw.MockState.CleanerPoweredOn = true;
            await WaitUntilAsync(() => rig.Starts >= 2,
                "inserting the next product after removal must auto-start the next test");
        }
        finally
        {
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task BatteryProduct_OverridesAcRecipe_AndStandbyClosesDcRelayWithPsuOutput()
    {
        await using var rig = await Rig.CreateAsync(enableStandby: true, PowerSupplyType.Ac, isBatteryProduct: true);
        rig.Settings.DcVoltageCompensation = 0.55;
        rig.Settings.DcVoltageDecimalPlaces = 1;
        rig.Engine.UpdateConfiguration(rig.Model, rig.Settings, new CalibrationProfile());
        rig.Engine.IsUseBarcodeEnabled = () => true;
        rig.Engine.GetCurrentBarcode = () => string.Empty;
        rig.Engine.IsBarcodeConfirmed = () => false;

        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);

            await WaitUntilAsync(
                () => rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.DcSupply)
                      && rig.Hw.MockState.PowerSupplyOutputOn,
                "battery product (effective DC supply) must close the DC relay and turn the PSU output on");

            Assert.False(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply));
            Assert.False(rig.Hw.MockState.AcOutputOn);
            // 直流设定值 = 试验电压 + 补偿，按小数位截断：220 + 0.55 -> 220.5
            Assert.Equal(220.5, rig.Hw.MockState.PowerSupplyVoltageSetpoint, 6);
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);
        }
        finally
        {
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task SwitchOff_CutsStandbySupply_AndRecipeChangeSwitchesRelayImmediately()
    {
        await using var rig = await Rig.CreateAsync(enableStandby: true, PowerSupplyType.Ac);
        rig.Engine.IsUseBarcodeEnabled = () => true;
        rig.Engine.GetCurrentBarcode = () => string.Empty;
        rig.Engine.IsBarcodeConfirmed = () => false;

        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await WaitUntilAsync(
                () => rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply)
                      && rig.Hw.MockState.AcOutputOn,
                "standby AC supply must be active before testing configuration changes");

            // 保存切换为直流配方：立即先断交流（源输出 + 继电器），再启动直流并闭合直流继电器。
            var dcModel = rig.Model;
            dcModel.PowerSupplyType = PowerSupplyType.Dc;
            dcModel.IsBatteryProduct = false;
            rig.Engine.UpdateConfiguration(dcModel, rig.Settings, new CalibrationProfile());
            await WaitUntilAsync(
                () => rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.DcSupply)
                      && rig.Hw.MockState.PowerSupplyOutputOn,
                "switching recipe to DC must close the DC relay and turn the PSU output on");
            Assert.False(rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply));
            Assert.False(rig.Hw.MockState.AcOutputOn);

            // 关闭全局开关：立即断源输出并断开两路继电器，不再保持待机供电。
            rig.Settings.EnableStandbyProductDetection = false;
            rig.Engine.UpdateConfiguration(rig.Model, rig.Settings, new CalibrationProfile());
            await WaitUntilAsync(
                () => !rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply)
                      && !rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.DcSupply)
                      && !rig.Hw.MockState.PowerSupplyOutputOn
                      && !rig.Hw.MockState.AcOutputOn,
                "turning the global switch off must cut standby source outputs and open both supply relays");
            Assert.NotEqual(TestPhase.Unsafe, rig.Engine.CurrentSnapshot.Phase);
            Assert.False(rig.Engine.IsTesting);
        }
        finally
        {
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task EmergencyStop_CutsStandbySupply_AndResetRestoresStandbyWithoutAutoStart()
    {
        await using var rig = await Rig.CreateAsync(enableStandby: true, PowerSupplyType.Ac);
        rig.Engine.IsUseBarcodeEnabled = () => true;
        rig.Engine.GetCurrentBarcode = () => string.Empty;
        rig.Engine.IsBarcodeConfirmed = () => false;

        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await WaitUntilAsync(
                () => rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply)
                      && rig.Hw.MockState.AcOutputOn,
                "standby AC supply must be active before emergency stop");

            rig.Hw.MockState.Input1Active = true;
            await WaitUntilAsync(() => rig.Engine.IsEmergencyStopActive,
                "emergency stop input must become active");
            await WaitUntilAsync(
                () => !rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply)
                      && !rig.Hw.MockState.AcOutputOn,
                "emergency stop must cut standby supply and open the AC relay");
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            // 急停复位后自动恢复待机供电（闭合继电器 + 源输出 ON），但不会立即自动开测。
            rig.Hw.MockState.Input1Active = false;
            await WaitUntilAsync(() => !rig.Engine.IsEmergencyStopActive,
                "emergency stop input must be released");
            await WaitUntilAsync(
                () => rig.Hw.MockState.IsOutputOn(rig.Hw.MockState.IoMap.AcSupply)
                      && rig.Hw.MockState.AcOutputOn,
                "emergency stop reset must automatically restore standby supply");
            await Task.Delay(700);
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);
        }
        finally
        {
            rig.Hw.MockState.Input1Active = false;
            await rig.Engine.StopMonitorAsync();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        DateTime deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out after {Timeout.TotalSeconds:0}s: {because}");
            await Task.Delay(25);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private Rig(HardwareManager hw, TestEngine engine, AppRuntimeSettings settings, VacuumModelSetting model)
        {
            Hw = hw;
            Engine = engine;
            Settings = settings;
            Model = model;
            Engine.SnapshotUpdated += snap =>
            {
                if (snap.Phase == TestPhase.WaitingStart) WaitingStart.TrySetResult();
                if (snap.Phase == TestPhase.StartingStep) Interlocked.Increment(ref _starts);
            };
        }

        public HardwareManager Hw { get; }
        public TestEngine Engine { get; }
        public AppRuntimeSettings Settings { get; }
        public VacuumModelSetting Model { get; }
        public TaskCompletionSource WaitingStart { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _starts;
        public int Starts => Volatile.Read(ref _starts);

        public static async Task<Rig> CreateAsync(bool enableStandby, PowerSupplyType supplyType, bool isBatteryProduct = false)
        {
            var hw = new HardwareManager();
            var settings = new AppRuntimeSettings
            {
                UseMockHardware = true,
                EnablePowerSupply = true,
                EnableAcPowerSource = true,
                EnableStandbyProductDetection = enableStandby,
                TestVoltage = 220
            };
            var model = new VacuumModelSetting
            {
                ModelName = "TEST-STANDBY",
                EnableOpenTest = true,
                EnableVacTest = false,
                QTime = 1,
                OpenHosize = 50,
                RotateVol = 220,
                PowerSupplyType = supplyType,
                IsBatteryProduct = isBatteryProduct,
                LegacyDivideMaxHBy3 = true
            };
            await hw.ApplySettingsAsync(settings, model.RotateVol);
            var engine = new TestEngine(
                hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            engine.UpdateConfiguration(model, settings, new CalibrationProfile());
            return new Rig(hw, engine, settings, model);
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.DisposeAsync();
            await Hw.DisposeAsync();
        }
    }
}
