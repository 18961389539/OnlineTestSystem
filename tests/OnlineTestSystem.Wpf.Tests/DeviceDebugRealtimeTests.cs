using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页实时刷新开关：开启后周期读取全部仪表与 IO 状态，关闭开关或离开页面即停止。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugRealtimeTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugRealtimeTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_realtime_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "debug.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private async Task<(HardwareManager Hw, DeviceDebugViewModel Vm)> CreateReadyAsync()
    {
        var repo = new OnlineTestRepository(_factory);
        var settings = await repo.GetRuntimeSettingsAsync();
        settings.UseMockHardware = true;
        await repo.SaveRuntimeSettingsAsync(settings);

        var hw = new HardwareManager();
        var vm = new DeviceDebugViewModel(hw, repo);
        await vm.InitializeAsync();
        return (hw, vm);
    }

    private static DeviceDebugPageView CreateLaidOutPage(DeviceDebugViewModel vm)
    {
        var page = new DeviceDebugPageView();
        page.BindViewModel(vm);
        page.Measure(new Size(1360, 820));
        page.Arrange(new Rect(0, 0, 1360, 820));
        page.UpdateLayout();
        return page;
    }

    [Fact]
    public Task RealtimeSwitch_PollsAllInstruments_AndStopsWhenSwitchedOffOrCleanedUp()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            vm.RealtimePollInterval = TimeSpan.FromMilliseconds(40);

            var page = CreateLaidOutPage(vm);
            var toggle = Assert.IsType<ToggleButton>(page.FindName("BtnDebugRealtimePolling"));
            Assert.False(toggle.IsChecked);

            try
            {
                // 开关未打开前，除初始化时异步回填的电源读数外，其它仪表尚未读取。
                Assert.Equal(string.Empty, vm.PressureValue);
                Assert.Equal(string.Empty, vm.Temperature);
                Assert.Equal(string.Empty, vm.Voltage);
                Assert.Equal(DebugChannelState.Unknown, vm.Channel1State);
                Assert.False(vm.AreInputChannelsExpanded);

                toggle.IsChecked = true;
                Assert.True(vm.IsRealtimePollingEnabled);
                Assert.True(vm.AreInputChannelsExpanded);

                // 开启后立即完成首拍：IO、负压、温湿度、电参、两台电源全部有值。
                Assert.NotEqual(string.Empty, vm.PressureValue);
                Assert.NotEqual(string.Empty, vm.Temperature);
                Assert.NotEqual(string.Empty, vm.Humidity);
                Assert.NotEqual(string.Empty, vm.AtmosphericPressure);
                Assert.NotEqual(string.Empty, vm.Voltage);
                Assert.NotEqual(string.Empty, vm.Current);
                Assert.NotEqual(string.Empty, vm.Power);
                Assert.NotEqual(string.Empty, vm.Frequency);
                Assert.Equal(DebugChannelState.Off, vm.Channel1State);
                Assert.Equal(DebugChannelState.Off, vm.Input1State);
                Assert.NotEqual("—", vm.PowerSupplyReadout);
                Assert.NotEqual("—", vm.AcPowerSourceReadout);

                // 外部状态变化后，下一拍自动刷新到界面。
                hw.MockState.SetInput(1, true);
                hw.MockState.SetOutput(3, true);
                await WaitUntilAsync(() =>
                    vm.Input1State == DebugChannelState.On && vm.Channel3State == DebugChannelState.On);

                // 关闭开关后不再轮询：之后的状态变化不会反映到界面。
                toggle.IsChecked = false;
                Assert.False(vm.IsRealtimePollingEnabled);
                hw.MockState.SetInput(1, false);
                hw.MockState.SetOutput(3, false);
                await Task.Delay(180);
                Assert.Equal(DebugChannelState.On, vm.Input1State);
                Assert.Equal(DebugChannelState.On, vm.Channel3State);

                // 再次开启后，离开页面（CleanupAsync）必须自动停止实时刷新并复位开关。
                toggle.IsChecked = true;
                await WaitUntilAsync(() => vm.Input1State == DebugChannelState.Off && vm.Channel3State == DebugChannelState.Off);
                await vm.CleanupAsync();
                Assert.False(vm.IsRealtimePollingEnabled);
                Assert.False(toggle.IsChecked);

                // 清理流程会把通道状态复位为 Unknown；此后即使现场输入变化也不应再被轮询写入。
                hw.MockState.SetInput(1, true);
                await Task.Delay(180);
                Assert.Equal(DebugChannelState.Unknown, vm.Input1State);
            }
            finally
            {
                vm.IsRealtimePollingEnabled = false;
            }
        });

    [Fact]
    public Task PollAllInstrumentsOnce_ReadsConnectedDevices_WithoutTouchingNotice()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                string noticeBefore = vm.DebugNotice;
                await vm.PollAllInstrumentsOnceAsync();

                Assert.NotEqual(string.Empty, vm.PressureValue);
                Assert.NotEqual(string.Empty, vm.Temperature);
                Assert.NotEqual(string.Empty, vm.Voltage);
                Assert.Equal(DebugChannelState.Off, vm.Input1State);
                Assert.Equal(noticeBefore, vm.DebugNotice);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed >= TimeSpan.FromSeconds(3))
                throw new TimeoutException("Condition not met within 3s.");
            await Task.Delay(10);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
