using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页程控电源面板：PSU / PA63000 设定、输出切换、互锁与清理兜底关断。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugSupplyTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugSupplyTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_supply_{Guid.NewGuid():N}");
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

    [Fact]
    public Task DebugSupplyPanel_TogglesPsuAndAcWithInterlockAndCleanup()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            settings.EnablePowerSupply = true;
            settings.EnableAcPowerSource = true;
            await repo.SaveRuntimeSettingsAsync(settings);

            await using var hw = new HardwareManager();
            var vm = new DeviceDebugViewModel(hw, repo);
            await vm.InitializeAsync();

            Assert.True(vm.IsPowerSupplyConnected);
            Assert.True(vm.IsAcPowerSourceConnected);
            // 初始电源读数在 InitializeAsync 末尾异步回填（不再阻塞进入调试页）；模拟模式下同步完成，进入后即有值。
            Assert.NotEqual("—", vm.PowerSupplyReadout);
            Assert.NotEqual("—", vm.AcPowerSourceReadout);

            vm.SupplyVoltageSetpoint = "24";
            vm.SupplyCurrentLimit = "5";
            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            Assert.True(vm.IsSupplyOutputOn);
            Assert.True(hw.MockState.PowerSupplyOutputOn);
            Assert.False(hw.MockState.AcOutputOn);
            Assert.Equal(24, hw.MockState.PowerSupplyVoltageSetpoint);
            Assert.Contains("ON", vm.PowerSupplyReadout);

            // 开启交流电源前必须先把 PSU 输出断开（互锁）
            vm.SupplyVoltageSetpoint = "230";
            vm.SupplyFrequencySetpoint = "50";
            vm.SupplyCurrentLimit = "10";
            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            Assert.True(hw.MockState.AcOutputOn);
            Assert.False(hw.MockState.PowerSupplyOutputOn);
            Assert.Equal(230, hw.MockState.AcVoltageSetpoint);
            Assert.Equal(50, hw.MockState.AcFrequencySetpoint);
            Assert.Contains("ON", vm.AcPowerSourceReadout);

            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            Assert.False(vm.IsSupplyOutputOn);
            Assert.False(hw.MockState.AcOutputOn);

            // 离开调试页时 CleanupAsync 必须兜底关闭仍开启的输出
            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            Assert.True(vm.IsSupplyOutputOn);
            await vm.CleanupAsync();
            Assert.False(hw.MockState.PowerSupplyOutputOn);
            Assert.False(vm.IsSupplyOutputOn);
        });

    /// <summary>
    /// 调试页必须真的把可编程电源面板画出来并绑到 ViewModel：
    /// 设定值写回、PSU/PA63000 各自读数与切换按钮、读取按钮命令、直流/交流互锁。
    /// 之前这些能力只存在于未挂载的旧调试窗口，页面上无处可点。
    /// </summary>
    [Fact]
    public Task DebugPage_ExposesSupplyPanel_BoundAndInterlockedAtTargetWidth()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            settings.EnablePowerSupply = true;
            settings.EnableAcPowerSource = true;
            await repo.SaveRuntimeSettingsAsync(settings);

            await using var hw = new HardwareManager();
            var vm = new DeviceDebugViewModel(hw, repo);
            await vm.InitializeAsync();

            var page = new DeviceDebugPageView();
            page.BindViewModel(vm);
            page.Measure(new Size(1360, 820));
            page.Arrange(new Rect(0, 0, 1360, 820));
            page.UpdateLayout();

            var card = Assert.IsType<Border>(page.FindName("SupplyDebugCard"));
            Assert.Equal(Visibility.Visible, card.Visibility);
            Assert.True(card.ActualWidth > 0 && card.ActualHeight > 0);
            Assert.True(card.ActualWidth <= 1360 + 0.5, $"supply card width {card.ActualWidth:0.0} exceeds page width");

            var plan = Assert.IsType<TextBlock>(page.FindName("SupplyPlanText"));
            Assert.False(string.IsNullOrWhiteSpace(plan.Text));

            var voltageBox = Assert.IsType<TextBox>(page.FindName("SupplyVoltageBox"));
            var freqBox = Assert.IsType<TextBox>(page.FindName("SupplyFrequencyBox"));
            var curBox = Assert.IsType<TextBox>(page.FindName("SupplyCurrentBox"));
            Assert.Equal("24", voltageBox.Text);
            Assert.Equal("50", freqBox.Text);
            // 调试页限流默认跟随当前配方（交流配方默认 HEC-1110 最大电流 30 A）。
            Assert.Equal("30", curBox.Text);

            var psuBtn = Assert.IsType<Button>(page.FindName("BtnTogglePsu"));
            var acBtn = Assert.IsType<Button>(page.FindName("BtnToggleAc"));
            Assert.True(psuBtn.IsEnabled);
            Assert.True(acBtn.IsEnabled);
            Assert.Same(vm.ToggleSupplyCommand, psuBtn.Command);
            Assert.Equal("psu", psuBtn.CommandParameter);
            Assert.Equal("ac", acBtn.CommandParameter);
            Assert.Same(vm.ReadSupplyCommand, Assert.IsType<Button>(page.FindName("BtnReadSupply")).Command);

            // 设定值输入框写回 ViewModel（开启输出前必须真正生效）。
            voltageBox.Text = "48";
            curBox.Text = "3";
            Assert.Equal("48", vm.SupplyVoltageSetpoint);
            Assert.Equal("3", vm.SupplyCurrentLimit);

            await vm.ToggleSupplyCommand.ExecuteAsync("psu");
            page.UpdateLayout();
            var psuReadout = Assert.IsType<TextBlock>(page.FindName("PsuReadoutText"));
            Assert.Contains("ON", psuReadout.Text);
            Assert.True(hw.MockState.PowerSupplyOutputOn);

            // 交流输出 ON 时互锁自动断开直流，面板读数同步刷新。
            await vm.ToggleSupplyCommand.ExecuteAsync("ac");
            page.UpdateLayout();
            var acReadout = Assert.IsType<TextBlock>(page.FindName("AcReadoutText"));
            Assert.Contains("ON", acReadout.Text);
            Assert.Contains("OFF", psuReadout.Text);
            Assert.True(hw.MockState.AcOutputOn);
            Assert.False(hw.MockState.PowerSupplyOutputOn);
            Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<TextBlock>(page.FindName("DebugNoticeText")).Text));

            await vm.CleanupAsync();
            Assert.False(hw.MockState.AcOutputOn);
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
