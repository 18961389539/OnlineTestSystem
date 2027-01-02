using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页 P2 细节：统一重连入口（含离线设备恢复与状态刷新）、
/// 首轮后台读数的页面级取消生命周期、扩展输出通道 Y9~Y16 的渲染与切换。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugP2Tests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugP2Tests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_p2_{Guid.NewGuid():N}");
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

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    [Fact]
    public Task ReconnectAll_ConnectsOfflineDevices_RefreshesStatus_AndButtonIsBound()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            // 模拟现场线缆松动/重插：多台设备掉线。
            await hw.IO.DisconnectAsync();
            await hw.Pressure.DisconnectAsync();
            await hw.Electric.DisconnectAsync();
            await hw.PowerSupply.DisconnectAsync();
            await hw.AcPowerSource.DisconnectAsync();
            await hw.TempHumi.DisconnectAsync();
            Assert.False(hw.IO.IsConnected);
            Assert.False(hw.Pressure.IsConnected);
            Assert.False(hw.TempHumi.IsConnected);

            var page = CreateLaidOutPage(vm);
            var reconnectButton = Assert.IsType<Button>(page.FindName("BtnReconnectAll"));
            Assert.Same(vm.ReconnectAllCommand, reconnectButton.Command);
            Assert.True(reconnectButton.IsEnabled);

            await vm.ReconnectAllCommand.ExecuteAsync(null);
            page.UpdateLayout();

            Assert.True(hw.IO.IsConnected);
            Assert.True(hw.Pressure.IsConnected);
            Assert.True(hw.Electric.IsConnected);
            Assert.True(hw.PowerSupply.IsConnected);
            Assert.True(hw.AcPowerSource.IsConnected);
            Assert.True(hw.TempHumi.IsConnected);
            Assert.True(vm.IsIoConnected);
            Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);
            Assert.Equal(Loc.T("MsgDebugReconnectAllOk", "All enabled devices are connected; status refreshed."), vm.DebugNotice);

            // 新接上的 IO 板卡会自动回读一次实际输出状态；电源读数同步刷新。
            Assert.Equal(DebugChannelState.Off, vm.Channel9State);
            Assert.Equal(DebugChannelState.Off, vm.PowerSupplyOutputState);
            Assert.Equal(DebugChannelState.Off, vm.AcPowerSourceOutputState);
            Assert.NotEqual("—", vm.PowerSupplyReadout);
            Assert.All(vm.DeviceStatusItems, item => Assert.True(item.IsOk));

            // BDSWL 同为常驻设备，重连全部时一并恢复连接。
            var bdswl = Assert.Single(vm.DeviceStatusItems, item => item.Name == "BDSWL");
            Assert.False(bdswl.IsDisabled);
            Assert.True(bdswl.IsOk);
            Assert.True(hw.TempHumi.IsConnected);
        });

    [Fact]
    public Task Cleanup_AfterRepeatedInitialize_DisposesPageCancelSource_AndStillTurnsEverythingOff()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            // 连续进入两次（替换页面取消源）后立即离开：不抛 ObjectDisposedException/挂起。
            await vm.InitializeAsync();
            await vm.InitializeAsync();
            await vm.ToggleChannelCommand.ExecuteAsync("9");
            Assert.True(hw.MockState.IsOutputOn(9));

            var failures = await vm.CleanupAsync();
            Assert.Empty(failures);
            Assert.False(hw.MockState.IsOutputOn(9));
            Assert.False(hw.IO.IsConnected);

            // 再次进入页面（新建取消源）仍能正常工作。
            await vm.InitializeAsync();
            Assert.True(hw.IO.IsConnected);
            Assert.True(vm.IsIoConnected);

            var failures2 = await vm.CleanupAsync();
            Assert.Empty(failures2);
        });

    [Fact]
    public Task ExtendedOutputs_RenderY9ToY16_AllowToggling_AndExpandAutomatically()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            // 默认映射把效率气缸2/3 分配到 Y9/Y10：扩展输出区默认展开，避免已接线通道被隐藏。
            Assert.True(vm.AreExtendedOutputsExpanded);
            Assert.StartsWith("Y9 ", vm.Channel9Label);
            Assert.StartsWith("Y16 ", vm.Channel16Label);

            var page = CreateLaidOutPage(vm);
            var panel = Assert.IsType<Grid>(page.FindName("ExtendedOutputsPanel"));
            var toggle = Assert.IsType<ToggleButton>(page.FindName("BtnToggleExtendedOutputs"));
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.True(toggle.IsChecked);

            // Y9~Y16 全部渲染出可操作的开关，并绑定到同一个通道切换命令。
            var switches = Descendants<ToggleButton>(panel).Where(b => b.CommandParameter is not null).ToArray();
            Assert.Equal(8, switches.Length);
            Assert.All(switches, b => Assert.Same(vm.ToggleChannelCommand, b.Command));
            Assert.Equal(new[] { "9", "10", "11", "12", "13", "14", "15", "16" },
                switches.Select(b => (string)b.CommandParameter).ToArray());
            Assert.Contains(Descendants<TextBlock>(panel), t => t.Text == vm.Channel9Label);

            var toggle9 = Assert.IsType<ToggleButton>(page.FindName("Channel9Toggle"));
            var toggle16 = Assert.IsType<ToggleButton>(page.FindName("Channel16Toggle"));

            await vm.ToggleChannelCommand.ExecuteAsync("9");
            page.UpdateLayout();
            Assert.True(hw.MockState.IsOutputOn(9));
            Assert.Equal(DebugChannelState.On, vm.Channel9State);
            Assert.True(toggle9.IsChecked);
            Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);

            await vm.ToggleChannelCommand.ExecuteAsync("16");
            page.UpdateLayout();
            Assert.True(hw.MockState.IsOutputOn(16));
            Assert.Equal(DebugChannelState.On, vm.Channel16State);
            Assert.True(toggle16.IsChecked);
            Assert.True(Descendants<TextBlock>(panel).Count(t => t.Text == Loc.T("LblChannelOn", "ON")) >= 2);

            // 可手动收起；折叠后回读到 Y9~Y16 有 ON 时自动重新展开。
            vm.AreExtendedOutputsExpanded = false;
            page.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, panel.Visibility);
            Assert.False(toggle.IsChecked);

            await vm.ToggleChannelCommand.ExecuteAsync("9"); // 关掉 Y9，只留 Y16 为 ON
            await vm.ReadIoStateCommand.ExecuteAsync(null);
            page.UpdateLayout();
            Assert.True(vm.AreExtendedOutputsExpanded);
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.Equal(DebugChannelState.On, vm.Channel16State);
            Assert.Equal(DebugChannelState.Off, vm.Channel9State);

            // 映射完全不用 Y9~Y16 时默认保持折叠。
            var mapWithoutExtended = new IoChannelMapping
            {
                DcSupply = 1, AcSupply = 2, OpenCylinder = 3, EtaCylinder = 4,
                EtaCylinder2 = 5, EtaCylinder3 = 6, YellowLight = 7, GreenLight = 8,
                RedLight = 1, Buzzer = 2
            };
            vm.ApplyIoMapping(mapWithoutExtended);
            Assert.False(vm.AreExtendedOutputsExpanded);
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
