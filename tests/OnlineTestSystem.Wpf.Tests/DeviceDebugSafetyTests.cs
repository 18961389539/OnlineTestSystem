using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页 P0 安全能力：全部输出关闭、离开清理兜底关断并回报失败项、
/// PSU/交流设定值独立与范围校验、操作提示与按钮状态。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugSafetyTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugSafetyTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_safety_{Guid.NewGuid():N}");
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

    private async Task<(OnlineTestRepository Repo, HardwareManager Hw, DeviceDebugViewModel Vm)> CreateReadyAsync()
    {
        var repo = new OnlineTestRepository(_factory);
        var settings = await repo.GetRuntimeSettingsAsync();
        settings.UseMockHardware = true;
        settings.EnablePowerSupply = true;
        settings.EnableAcPowerSource = true;
        await repo.SaveRuntimeSettingsAsync(settings);

        var hw = new HardwareManager();
        var vm = new DeviceDebugViewModel(hw, repo);
        await vm.InitializeAsync();
        return (repo, hw, vm);
    }

    [Fact]
    public Task TurnOffAllOutputs_ClosesIoChannelsAndSupplies_AndReportsSuccess()
        => _ui.RunAsync(async () =>
        {
            var (_, hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            await vm.ToggleChannelCommand.ExecuteAsync("3");
            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            Assert.Equal(DebugChannelState.On, vm.Channel3State);
            Assert.True(hw.MockState.IsOutputOn(3));
            Assert.True(hw.MockState.AcOutputOn);
            Assert.True(vm.IsSupplyOutputOn);
            Assert.NotEmpty(vm.GetActiveOutputLabels());

            await vm.TurnOffAllOutputsCommand.ExecuteAsync(null);

            for (int ch = 1; ch <= 16; ch++)
                Assert.False(hw.MockState.IsOutputOn(ch), $"channel {ch} should be OFF");
            Assert.False(hw.MockState.AcOutputOn);
            Assert.False(hw.MockState.PowerSupplyOutputOn);
            Assert.Equal(DebugChannelState.Off, vm.Channel3State);
            Assert.False(vm.IsSupplyOutputOn);
            Assert.Empty(vm.GetActiveOutputLabels());
            Assert.Equal(Loc.T("MsgDebugAllOutputsOffOk", "All outputs are OFF."), vm.DebugNotice);
        });

    [Fact]
    public Task Cleanup_ClosesIoOutputsAndSupplies_ThenDisconnects()
        => _ui.RunAsync(async () =>
        {
            var (_, hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            await vm.ToggleChannelCommand.ExecuteAsync("3");
            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            Assert.True(hw.MockState.IsOutputOn(3));
            Assert.True(hw.MockState.PowerSupplyOutputOn);

            var failures = await vm.CleanupAsync();

            Assert.Empty(failures);
            for (int ch = 1; ch <= 16; ch++)
                Assert.False(hw.MockState.IsOutputOn(ch), $"channel {ch} should be OFF");
            Assert.False(hw.MockState.PowerSupplyOutputOn);
            Assert.False(hw.MockState.AcOutputOn);
            Assert.Equal(DebugChannelState.Unknown, vm.Channel3State);
            Assert.False(vm.IsSupplyOutputOn);
            Assert.False(hw.IO.IsConnected);
        });

    [Fact]
    public Task Cleanup_ReportsUnconfirmed_WhenIoDisconnectedWithActiveChannel()
        => _ui.RunAsync(async () =>
        {
            var (_, hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            await vm.ToggleChannelCommand.ExecuteAsync("3");
            string activeLabel = vm.Channel3Label;
            // 模拟线缆被拔掉：此时通道仍处于 ON，但清理阶段已无法下发关断命令。
            await hw.IO.DisconnectAsync();

            var failures = await vm.CleanupAsync();

            Assert.Contains(failures, failure => failure.Contains(activeLabel));
            Assert.Equal(DebugChannelState.Unknown, vm.Channel3State);
            Assert.False(vm.IsIoConnected);
        });

    [Fact]
    public Task GetActiveOutputLabels_ListsChannelLabelAndSupplyDevice()
        => _ui.RunAsync(async () =>
        {
            var (_, hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            await vm.ToggleChannelCommand.ExecuteAsync("3");
            await vm.ToggleSupplyCommand.ExecuteAsync("ac");

            var active = vm.GetActiveOutputLabels();
            Assert.Contains(vm.Channel3Label, active);
            Assert.Contains(Loc.T("SupplyPlanDeviceAc", "HEC-1110 (AC)"), active);

            await vm.CleanupAsync();
            Assert.Empty(vm.GetActiveOutputLabels());
        });

    [Fact]
    public Task InvalidSetpoints_DisableTurnOn_ButStillAllowTurnOffRunningOutput()
        => _ui.RunAsync(async () =>
        {
            var (_, hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            Assert.True(vm.ToggleSupplyCommand.CanExecute("psu"));
            Assert.True(vm.ToggleSupplyCommand.CanExecute("ac"));

            // 交流电压上限 300 V；频率 45~120 Hz；限流上限 30 A。
            vm.AcVoltageSetpoint = "350";
            Assert.True(vm.IsAcVoltageInvalid);
            Assert.True(vm.HasAcSetpointError);
            Assert.False(string.IsNullOrWhiteSpace(vm.AcSetpointError));
            Assert.False(vm.ToggleSupplyCommand.CanExecute("ac"));
            Assert.True(vm.ToggleSupplyCommand.CanExecute("psu"));
            vm.AcVoltageSetpoint = "220";
            Assert.False(vm.IsAcVoltageInvalid);
            Assert.True(vm.ToggleSupplyCommand.CanExecute("ac"));

            vm.AcFrequencySetpoint = "30";
            Assert.True(vm.IsAcFrequencyInvalid);
            Assert.False(vm.ToggleSupplyCommand.CanExecute("ac"));
            vm.AcFrequencySetpoint = "50";
            vm.AcCurrentLimit = "31";
            Assert.True(vm.IsAcCurrentInvalid);
            vm.AcCurrentLimit = "10";

            // PSU 限流上限为设备最大值 20 A；非数字也判为非法。
            vm.PsuCurrentLimit = "25";
            Assert.True(vm.IsPsuCurrentInvalid);
            Assert.False(vm.ToggleSupplyCommand.CanExecute("psu"));
            vm.PsuCurrentLimit = "abc";
            Assert.True(vm.IsPsuCurrentInvalid);
            vm.PsuVoltageSetpoint = "999";
            Assert.True(vm.IsPsuVoltageInvalid);
            vm.PsuVoltageSetpoint = "24";
            vm.PsuCurrentLimit = "5";
            Assert.True(vm.ToggleSupplyCommand.CanExecute("psu"));

            // 绕过 CanExecute 直接执行命令也不会把越界值下发到硬件。
            vm.AcVoltageSetpoint = "350";
            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            Assert.False(hw.MockState.AcOutputOn);
            Assert.Equal(
                Loc.F("MsgAcSetpointInvalid",
                    "AC source setpoints are invalid: voltage must be > 0 and at most {0} V; frequency must be {1}-{2} Hz; current limit must be > 0 and at most {3} A.",
                    "300", "45", "120", "30"),
                vm.DebugNotice);
            vm.AcVoltageSetpoint = "220";

            // 输出已开启后即使把设定值改非法，也必须仍能关闭输出。
            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            Assert.True(hw.MockState.PowerSupplyOutputOn);
            vm.PsuVoltageSetpoint = "999";
            Assert.False(vm.IsPsuSetpointsValid);
            Assert.True(vm.ToggleSupplyCommand.CanExecute("psu"));
            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            Assert.False(hw.MockState.PowerSupplyOutputOn);
            Assert.False(vm.IsSupplyOutputOn);
        });

    [Fact]
    public Task DebugPage_ExposesAllOutputsOffButton_InlineSetpointErrors_AndDynamicToggleText()
        => _ui.RunAsync(async () =>
        {
            var (_, hw, vm) = await CreateReadyAsync();
            await using var _ = hw;

            var page = new DeviceDebugPageView();
            page.BindViewModel(vm);
            page.Measure(new Size(1360, 820));
            page.Arrange(new Rect(0, 0, 1360, 820));
            page.UpdateLayout();

            var allOff = Assert.IsType<Button>(page.FindName("BtnAllOutputsOff"));
            Assert.Same(vm.TurnOffAllOutputsCommand, allOff.Command);
            Assert.True(allOff.IsEnabled);

            var psuVoltageBox = Assert.IsType<TextBox>(page.FindName("PsuVoltageBox"));
            var errorText = Assert.IsType<TextBlock>(page.FindName("PsuSetpointErrorText"));
            Assert.Equal(Visibility.Collapsed, errorText.Visibility);
            Assert.Equal(false, psuVoltageBox.Tag);

            vm.PsuVoltageSetpoint = "999";
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, errorText.Visibility);
            Assert.False(string.IsNullOrWhiteSpace(errorText.Text));
            Assert.Equal(true, psuVoltageBox.Tag);
            vm.PsuVoltageSetpoint = "24";
            page.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, errorText.Visibility);
            Assert.Equal(false, psuVoltageBox.Tag);

            var psuBtn = Assert.IsType<Button>(page.FindName("BtnTogglePsu"));
            string initialToggleText = vm.PsuToggleText;
            Assert.Equal(initialToggleText, psuBtn.Content);
            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            page.UpdateLayout();
            Assert.Equal(vm.PsuToggleText, psuBtn.Content);
            Assert.NotEqual(initialToggleText, psuBtn.Content); // 已变为「关闭输出」文案
            Assert.True(psuBtn.IsEnabled);
            Assert.Contains("ON", Assert.IsType<TextBlock>(page.FindName("PsuReadoutText")).Text);
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
