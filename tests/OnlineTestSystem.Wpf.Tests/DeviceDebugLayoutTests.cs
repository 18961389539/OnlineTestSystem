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
/// 设备调试页 P1 交互与布局：顶部常驻分级提示、设备状态总览与卡片顺序、
/// 可折叠输入通道、点选即切换的负压单位、电源输出状态徽标。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugLayoutTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugLayoutTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_layout_{Guid.NewGuid():N}");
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

    private async Task<(HardwareManager Hw, DeviceDebugViewModel Vm)> CreateReadyAsync(bool enableTempHumi = false)
    {
        var repo = new OnlineTestRepository(_factory);
        var settings = await repo.GetRuntimeSettingsAsync();
        settings.UseMockHardware = true;
        settings.EnablePowerSupply = true;
        settings.EnableAcPowerSource = true;
        settings.EnableTempHumiSensor = enableTempHumi;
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
    public Task NoticeBar_IsPinnedAboveScroll_AndReflectsSuccessAndErrorSeverity()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            Assert.True(vm.HasDebugNotice);
            Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);

            var page = CreateLaidOutPage(vm);
            var host = Assert.IsType<Grid>(page.FindName("DebugHost"));
            var noticeBar = Assert.IsType<Border>(page.FindName("DebugNoticeBar"));
            var noticeText = Assert.IsType<TextBlock>(page.FindName("DebugNoticeText"));
            var scroll = Assert.IsType<ScrollViewer>(VisualTreeHelper.GetChild(host, VisualTreeHelper.GetChildrenCount(host) - 1));

            // 提示条固定在根 Grid 第 0 行（ScrollViewer 之外），滚动内容不会把它带走。
            Assert.Same(host, VisualTreeHelper.GetParent(noticeBar));
            Assert.Equal(0, Grid.GetRow(noticeBar));
            Assert.Equal(1, Grid.GetRow(scroll));
            Assert.Contains(noticeText, Descendants<TextBlock>(noticeBar));
            Assert.Equal(Visibility.Visible, noticeBar.Visibility);
            Assert.Equal(DebugNoticeSeverity.Success, noticeBar.Tag);
            Assert.False(string.IsNullOrWhiteSpace(noticeText.Text));

            // 非法设定值直接触发错误提示：提示条仍然是同一位置，但语义级别变为 Error。
            vm.AcVoltageSetpoint = "350";
            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            page.UpdateLayout();

            Assert.Equal(DebugNoticeSeverity.Error, vm.DebugNoticeSeverity);
            Assert.Equal(DebugNoticeSeverity.Error, noticeBar.Tag);
            Assert.Equal(Visibility.Visible, noticeBar.Visibility);
            Assert.Equal(vm.DebugNotice, noticeText.Text);
            Assert.Equal(0, Grid.GetRow(noticeBar));
        });

    [Fact]
    public Task DeviceStatusStrip_ListsSixDevices_AndPageOrderPutsSafetyAndSupplyFirst()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync(enableTempHumi: false);
            await using var _ = hw;

            Assert.Equal(6, vm.DeviceStatusItems.Count);
            Assert.Equal(new[] { "4I4D IO", "218A", "BDSWL", "ZWD415", "PSU", "HEC-1110" },
                vm.DeviceStatusItems.Select(item => item.Name).ToArray());
            Assert.All(vm.DeviceStatusItems.Where(item => item.Name != "BDSWL"), item => Assert.True(item.IsOk));
            var bdswl = Assert.Single(vm.DeviceStatusItems, item => item.Name == "BDSWL");
            Assert.True(bdswl.IsDisabled);
            Assert.False(bdswl.IsOk);
            Assert.Equal(Loc.T("LblDeviceDisabled", "Disabled"), bdswl.StatusText);

            var page = CreateLaidOutPage(vm);
            var strip = Assert.IsType<Border>(page.FindName("DeviceStatusStrip"));
            var itemsControl = Assert.Single(Descendants<ItemsControl>(strip));
            Assert.Equal(6, itemsControl.Items.Count);

            // 首屏顺序：设备总览 → 安全警示/全部关闭 → IO 卡片 → 程控电源卡片。
            var banner = Assert.IsType<Border>(page.FindName("DebugSafetyBanner"));
            var ioCard = Assert.IsType<Border>(page.FindName("IoDebugCard"));
            var supplyCard = Assert.IsType<Border>(page.FindName("SupplyDebugCard"));
            Assert.DoesNotContain(ioCard, Descendants<Border>(banner));
            var stack = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(strip));
            int stripIndex = stack.Children.IndexOf(strip);
            int bannerIndex = stack.Children.IndexOf(banner);
            int ioIndex = stack.Children.IndexOf(ioCard);
            int supplyIndex = stack.Children.IndexOf(supplyCard);
            Assert.True(stripIndex >= 0 && stripIndex < bannerIndex, "status strip should come before safety banner");
            Assert.True(bannerIndex < ioIndex, "safety banner should come before IO card");
            Assert.True(ioIndex < supplyIndex, "supply card should follow IO card instead of being last");
        });

    [Fact]
    public Task InputChannels_CollapsedByDefault_ExpandAfterRead_AndToggleButtonBinds()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            Assert.False(vm.AreInputChannelsExpanded);
            var page = CreateLaidOutPage(vm);
            var panel = Assert.IsType<UniformGrid>(page.FindName("InputChannelsPanel"));
            var toggle = Assert.IsType<ToggleButton>(page.FindName("BtnToggleInputs"));
            Assert.False(toggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, panel.Visibility);

            // 读取 IO 状态后自动展开输入区，并带入真实输入状态。
            hw.MockState.Input1Active = true;
            await vm.ReadIoStateCommand.ExecuteAsync(null);
            page.UpdateLayout();
            Assert.True(vm.AreInputChannelsExpanded);
            Assert.Equal(DebugChannelState.On, vm.Input1State);
            Assert.Equal(Visibility.Visible, panel.Visibility);
            Assert.True(toggle.IsChecked);
            Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);

            // 折叠按钮与 ViewModel 双向绑定，可手动收起。
            toggle.IsChecked = false;
            page.UpdateLayout();
            Assert.False(vm.AreInputChannelsExpanded);
            Assert.Equal(Visibility.Collapsed, panel.Visibility);
        });

    [Fact]
    public Task SupplyOutputStateBadges_StartAsUnknownOrOff_ThenTrackReadBack()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            // 进入页面后的首轮回读（Mock 同步完成）：两台电源均为 OFF。
            Assert.Equal(DebugChannelState.Off, vm.PowerSupplyOutputState);
            Assert.Equal(DebugChannelState.Off, vm.AcPowerSourceOutputState);

            var page = CreateLaidOutPage(vm);
            var psuBadge = Assert.IsType<Border>(page.FindName("PsuOutputStateBadge"));
            var acBadge = Assert.IsType<Border>(page.FindName("AcOutputStateBadge"));
            Assert.Equal(DebugChannelState.Off, psuBadge.Tag);
            Assert.Equal(DebugChannelState.Off, acBadge.Tag);
            var psuBadgeText = Assert.Single(Descendants<TextBlock>(psuBadge));
            Assert.Equal(Loc.T("LblChannelOff", "OFF"), psuBadgeText.Text);

            // 输出状态未知时显示 N/A，不把没读到误显示成 OFF。
            vm.PowerSupplyOutputState = DebugChannelState.Unknown;
            page.UpdateLayout();
            Assert.Equal(Loc.T("LblChannelUnknown", "N/A"), Assert.Single(Descendants<TextBlock>(psuBadge)).Text);

            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            page.UpdateLayout();
            Assert.Equal(DebugChannelState.On, vm.AcPowerSourceOutputState);
            Assert.Equal(DebugChannelState.On, acBadge.Tag);
            var acBadgeText = Assert.Single(Descendants<TextBlock>(acBadge));
            Assert.Equal(Loc.T("LblChannelOn", "ON"), acBadgeText.Text);
            Assert.Equal(Loc.T("MsgSupplyOnOk", "Programmable supply output ON."), vm.DebugNotice);
            Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);
        });

    [Fact]
    public Task PressureUnit_SelectingRadioSwitchesGauge_ThenReReadsAndSyncsSelection()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            Assert.Equal(PressureUnit.KPa, hw.MockState.CurrentUnit);
            Assert.True(vm.IsKpaUnit);
            Assert.False(vm.IsInH2OUnit);
            Assert.Equal("kPa", vm.PressureUnitLabel);

            var page = CreateLaidOutPage(vm);
            var kpaRadio = Assert.IsType<RadioButton>(page.FindName("RbPressureKpa"));
            var inH2ORadio = Assert.IsType<RadioButton>(page.FindName("RbPressureInH2O"));
            Assert.Same(vm.SetPressureUnitCommand, kpaRadio.Command);
            Assert.Same(vm.SetPressureUnitCommand, inH2ORadio.Command);
            Assert.Equal("kPa", kpaRadio.CommandParameter);
            Assert.Equal("inH2O", inH2ORadio.CommandParameter);
            Assert.Null(page.FindName("BtnSwitchVacuumUnit")); // 旧的独立切换按钮已移除
            Assert.True(kpaRadio.IsChecked);
            Assert.False(inH2ORadio.IsChecked);

            // 模拟点击 In.H2O 单选：绑定先把选中态写入 VM，随后命令切表并自动重读。
            vm.IsKpaUnit = false;
            vm.IsInH2OUnit = true;
            await vm.SetPressureUnitCommand.ExecuteAsync("inH2O");
            page.UpdateLayout();

            Assert.Equal(PressureUnit.InH2O, hw.MockState.CurrentUnit);
            Assert.Equal("In.H2O", vm.PressureUnitLabel);
            Assert.True(vm.IsInH2OUnit);
            Assert.False(vm.IsKpaUnit);
            Assert.False(string.IsNullOrWhiteSpace(vm.PressureValue)); // 切换后已自动重读
            Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);
            Assert.Equal(Loc.F("MsgUnitSwitched", "218A unit switched to {0}.", "In.H2O"), vm.DebugNotice);
            Assert.True(inH2ORadio.IsChecked);
            Assert.False(kpaRadio.IsChecked);

            // 切回 kPa 同样立即生效并刷新读数。
            vm.IsKpaUnit = true;
            vm.IsInH2OUnit = false;
            await vm.SetPressureUnitCommand.ExecuteAsync("kPa");
            page.UpdateLayout();
            Assert.Equal(PressureUnit.KPa, hw.MockState.CurrentUnit);
            Assert.Equal("kPa", vm.PressureUnitLabel);
            Assert.True(kpaRadio.IsChecked);
            Assert.False(inH2ORadio.IsChecked);
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
