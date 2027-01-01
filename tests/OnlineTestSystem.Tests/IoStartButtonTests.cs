using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// IO 启动按钮（左手启动 X2 / 右手启动 X3，通道可配置）：
/// 上升沿经统一启动入口 RequestStart 开测；按住不放不重复触发；测试中按启动按钮忽略；
/// 启动守卫拒绝时发布原因且不开测；急停期间启动按钮不能开测。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class IoStartButtonTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>等输入轮询建立基线（两拍 250ms 周期以上），避免「按下」发生在首帧基线采样之前。</summary>
    private static readonly TimeSpan BaselineSettle = TimeSpan.FromMilliseconds(700);

    [Fact]
    public async Task LeftStartButton_RisingEdge_StartsTest_AndHeldButtonDoesNotRetriggerUntilReleasedAndPressedAgain()
    {
        await using Rig rig = await Rig.CreateAsync();
        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);

            // 默认映射 X2 = 左手启动：按下上升沿开测。
            rig.Hw.MockState.Input2Active = true;
            await rig.Started.Task.WaitAsync(Timeout);
            Assert.Equal(1, rig.Starts);

            // 一直按住不放：测试结束回到等待启动后不应自动再开一台。
            await rig.Completed.Task.WaitAsync(Timeout);
            await rig.ReturnedToWaiting.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);
            Assert.Equal(1, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            // 释放再按一次才产生新的上升沿，允许下一台开测。
            rig.Hw.MockState.Input2Active = false;
            await Task.Delay(500);
            rig.Hw.MockState.Input2Active = true;
            await WaitUntilAsync(() => rig.Starts >= 2,
                "releasing and pressing the start button again must start the next test");
        }
        finally
        {
            rig.Hw.MockState.Input2Active = false;
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task StartButtons_FollowConfiguredIoMapping_AndIgnoreUnmappedInput()
    {
        // 把左手/右手启动改到 X5/X6：默认的 X2/X3 不再是启动按钮。
        string mapJson = new IoChannelMapping { LeftStart = 5, RightStart = 6 }.ToJson();
        await using Rig rig = await Rig.CreateAsync(mapJson);
        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);

            rig.Hw.MockState.Input2Active = true;
            await Task.Delay(BaselineSettle);
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            // 自定义映射的右手启动 X6 上升沿开测。
            rig.Hw.MockState.SetInput(6, true);
            await rig.Started.Task.WaitAsync(Timeout);
            Assert.Equal(1, rig.Starts);
        }
        finally
        {
            rig.Hw.MockState.Input2Active = false;
            rig.Hw.MockState.SetInput(5, false);
            rig.Hw.MockState.SetInput(6, false);
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task StartButton_HeldWhenMonitorStarts_DoesNotAutoStartUntilReleasedAndPressedAgain()
    {
        await using Rig rig = await Rig.CreateAsync();
        try
        {
            // 监控启动前已经按住启动按钮：首帧只是基线，不能当作一次新按下。
            rig.Hw.MockState.Input2Active = true;
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            rig.Hw.MockState.Input2Active = false;
            await Task.Delay(500);
            rig.Hw.MockState.Input2Active = true;
            await rig.Started.Task.WaitAsync(Timeout);
            Assert.Equal(1, rig.Starts);
        }
        finally
        {
            rig.Hw.MockState.Input2Active = false;
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task StartButton_WhenUnifiedStartGuardRejects_PublishesReasonAndStartsNothing()
    {
        await using Rig rig = await Rig.CreateAsync();
        bool requireBarcode = true;
        rig.Engine.IsUseBarcodeEnabled = () => requireBarcode;
        rig.Engine.GetCurrentBarcode = () => string.Empty;
        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);

            // 启用条码但未扫码：与界面按钮/F9 相同，走统一守卫并给出明确原因。
            rig.Hw.MockState.Input2Active = true;
            await WaitUntilAsync(
                () => rig.Engine.CurrentSnapshot.StartBlockReasonCode == StartBlockCodes.BarcodeInvalid,
                "IO start button must go through the unified start guard and publish the rejection reason");
            Assert.Equal(0, rig.Starts);
            Assert.False(rig.Engine.IsTesting);

            // 解除拒绝条件后，释放再按一次即可正常开测。
            rig.Hw.MockState.Input2Active = false;
            requireBarcode = false;
            await Task.Delay(500);
            rig.Hw.MockState.Input2Active = true;
            await rig.Started.Task.WaitAsync(Timeout);
            Assert.Equal(1, rig.Starts);
        }
        finally
        {
            rig.Hw.MockState.Input2Active = false;
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task StartButton_PressedDuringTest_IsIgnoredWithoutSecondStartOrRejectionMessage()
    {
        await using Rig rig = await Rig.CreateAsync(qTime: 3);
        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);

            rig.Hw.MockState.Input2Active = true;
            await rig.Started.Task.WaitAsync(Timeout);
            Assert.True(rig.Engine.IsTesting);
            Assert.Equal(1, rig.Starts);

            // 测试进行中释放再按一次：不重复开测，也不发布「测试进行中」的拒绝原因覆盖步骤提示。
            rig.Hw.MockState.Input2Active = false;
            await Task.Delay(500);
            rig.Hw.MockState.Input2Active = true;
            await Task.Delay(700);

            Assert.Equal(1, rig.Starts);
            Assert.Equal(string.Empty, rig.Engine.CurrentSnapshot.StartBlockReasonCode);
            lock (rig.Logs)
            {
                Assert.Equal(1, rig.Logs.Count(msg => msg.Contains("IO start input X2 pressed", StringComparison.Ordinal)));
            }
        }
        finally
        {
            rig.Hw.MockState.Input2Active = false;
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public async Task StartButton_WhileEmergencyStopActive_IsDeniedUntilEmergencyStopIsReset()
    {
        await using Rig rig = await Rig.CreateAsync();
        try
        {
            rig.Engine.StartMonitor();
            await rig.WaitingStart.Task.WaitAsync(Timeout);
            await Task.Delay(BaselineSettle);

            rig.Hw.MockState.Input1Active = true;
            await WaitUntilAsync(() => rig.Engine.IsEmergencyStopActive,
                "emergency stop input must become active");

            rig.Hw.MockState.Input2Active = true;
            await WaitUntilAsync(
                () => rig.Engine.CurrentSnapshot.StartBlockReasonCode == StartBlockCodes.EmergencyStop,
                "start button must be denied while the emergency stop is active");
            Assert.Equal(0, rig.Starts);

            // 复位急停并释放启动按钮后重新按下才允许开测（急停期间按住不会在复位瞬间补启动）。
            rig.Hw.MockState.Input2Active = false;
            rig.Hw.MockState.Input1Active = false;
            await WaitUntilAsync(() => !rig.Engine.IsEmergencyStopActive,
                "emergency stop input must be released");
            await Task.Delay(500);
            rig.Hw.MockState.Input2Active = true;
            await rig.Started.Task.WaitAsync(Timeout);
            Assert.Equal(1, rig.Starts);
        }
        finally
        {
            rig.Hw.MockState.Input1Active = false;
            rig.Hw.MockState.Input2Active = false;
            await rig.Engine.StopMonitorAsync();
        }
    }

    [Fact]
    public void StartGuard_DeniesWhenDiskSpaceBlocked()
    {
        var guard = new TestStartGuard();
        var result = guard.Evaluate(new TestStartContext
        {
            Phase = TestPhase.WaitingStart,
            DiskSpaceBlocked = true
        });

        Assert.False(result.Allowed);
        Assert.Equal(StartBlockCodes.DiskSpaceBlocked, result.ReasonCode);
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
        private Rig(HardwareManager hw, TestEngine engine)
        {
            Hw = hw;
            Engine = engine;
            Engine.LogMessage += msg => { lock (Logs) Logs.Add(msg); };
            Engine.SnapshotUpdated += snap =>
            {
                if (snap.Phase == TestPhase.WaitingStart)
                {
                    WaitingStart.TrySetResult();
                    if (Completed.Task.IsCompleted) ReturnedToWaiting.TrySetResult();
                }
                if (snap.Phase == TestPhase.Completed) Completed.TrySetResult();
                if (snap.Phase == TestPhase.StartingStep)
                {
                    Interlocked.Increment(ref _starts);
                    Started.TrySetResult();
                }
            };
        }

        public HardwareManager Hw { get; }
        public TestEngine Engine { get; }
        public List<string> Logs { get; } = new();
        public TaskCompletionSource WaitingStart { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReturnedToWaiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _starts;
        public int Starts => Volatile.Read(ref _starts);

        public static async Task<Rig> CreateAsync(string? ioChannelMapJson = null, int qTime = 1)
        {
            var hw = new HardwareManager();
            var settings = new AppRuntimeSettings
            {
                UseMockHardware = true,
                IoChannelMapJson = ioChannelMapJson ?? string.Empty
            };
            var model = new VacuumModelSetting
            {
                ModelName = "TEST-IO-START",
                EnableOpenTest = true,
                EnableVacTest = false,
                QTime = qTime,
                OpenHosize = 50,
                RotateVol = 220
            };
            await hw.ApplySettingsAsync(settings, model.RotateVol);
            var engine = new TestEngine(
                hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
            engine.UpdateConfiguration(model, settings, new CalibrationProfile());
            return new Rig(hw, engine);
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.DisposeAsync();
            await Hw.DisposeAsync();
        }
    }
}
