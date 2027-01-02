using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页增强能力：
/// 单设备独立重连/断开/读取与串口信息、输入变化事件、电源预设/偏差/自动断电、
/// 218A 信息/零点、实时趋势与 CSV、会话录制、按功能测试 IO、现场信息复制。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugEnhancedTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugEnhancedTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_enh_{Guid.NewGuid():N}");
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
    public Task DeviceConnections_ShowSerialInfo_AndIndependentReconnectDisconnectRead()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                Assert.Equal(6, vm.DeviceConnections.Count);
                Assert.Equal(new[] { "IO板卡", "218A", "BDSWL", "ZWD415", "PSU", "HEC-1110" },
                    vm.DeviceConnections.Select(x => x.Name).ToArray());
                Assert.All(vm.DeviceConnections, item =>
                {
                    Assert.Contains("COM", item.PortText);
                    Assert.Contains("#", item.PortText);
                    Assert.True(item.IsConnected);
                });

                var pressureItem = vm.DeviceConnections.Single(x => x.Name == "218A");
                string beforeRead = pressureItem.LastReadText;
                await vm.ReadDeviceCommand.ExecuteAsync(OnlineTestSystem.Core.Models.DeviceKind.Pressure);
                Assert.NotEqual(beforeRead, pressureItem.LastReadText);
                Assert.NotEqual("—", pressureItem.DurationText);
                Assert.Equal(string.Empty, pressureItem.LastErrorText);

                await vm.DisconnectDeviceCommand.ExecuteAsync(OnlineTestSystem.Core.Models.DeviceKind.Pressure);
                Assert.False(hw.Pressure.IsConnected);
                Assert.False(pressureItem.IsConnected);
                Assert.NotEqual(DebugNoticeSeverity.Error, vm.DebugNoticeSeverity);

                await vm.ReconnectDeviceCommand.ExecuteAsync(OnlineTestSystem.Core.Models.DeviceKind.Pressure);
                Assert.True(hw.Pressure.IsConnected);
                Assert.True(pressureItem.IsConnected);
                Assert.NotEqual(string.Empty, vm.PressureValue);
                Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);

                // 安全边界：IO 有输出开启时禁止独立断开/重连，避免留下失控的带电/带气输出。
                await vm.ToggleChannelCommand.ExecuteAsync("3");
                Assert.True(hw.MockState.IsOutputOn(3));
                await vm.DisconnectDeviceCommand.ExecuteAsync(OnlineTestSystem.Core.Models.DeviceKind.Io);
                Assert.True(hw.IO.IsConnected);
                Assert.Equal(DebugNoticeSeverity.Warning, vm.DebugNoticeSeverity);
                await vm.ReconnectDeviceCommand.ExecuteAsync(OnlineTestSystem.Core.Models.DeviceKind.Io);
                Assert.True(hw.IO.IsConnected);
                Assert.True(hw.MockState.IsOutputOn(3));
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task InputEvents_RecordTransitions_AndExportCsv()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                await vm.PollAllInstrumentsOnceAsync();
                Assert.Empty(vm.InputEvents); // 首次 Unknown→Off 不算变化事件

                hw.MockState.SetInput(1, true);
                await vm.PollAllInstrumentsOnceAsync();
                var onEvent = Assert.Single(vm.InputEvents);
                Assert.Contains("X1", onEvent.ChannelText);
                Assert.Equal(Loc.T("LblChannelOn", "ON"), onEvent.StateText);
                Assert.True(vm.HasInputEvents);

                hw.MockState.SetInput(1, false);
                await vm.PollAllInstrumentsOnceAsync();
                Assert.Equal(2, vm.InputEvents.Count);
                Assert.Equal(Loc.T("LblChannelOff", "OFF"), vm.InputEvents[0].StateText);

                vm.ClearInputEventsCommand.Execute(null);
                Assert.Empty(vm.InputEvents);
                Assert.False(vm.HasInputEvents);

                hw.MockState.SetInput(1, true);
                await vm.PollAllInstrumentsOnceAsync();
                string csv = vm.BuildInputEventsCsv();
                Assert.Contains("Time,Channel,State", csv);
                Assert.Contains("X1", csv);
                Assert.Contains(Loc.T("LblChannelOn", "ON"), csv);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task SupplyEnhancements_Presets_Deviation_AndAutoOffTimer()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                vm.ApplySupplyPresetCommand.Execute("psu24");
                Assert.Equal("24", vm.PsuVoltageSetpoint);
                vm.ApplySupplyPresetCommand.Execute("psu48");
                Assert.Equal("48", vm.PsuVoltageSetpoint);
                vm.ApplySupplyPresetCommand.Execute("ac230_50");
                Assert.Equal("230", vm.AcVoltageSetpoint);
                Assert.Equal("50", vm.AcFrequencySetpoint);
                vm.ApplySupplyPresetCommand.Execute("ac220_60");
                Assert.Equal("220", vm.AcVoltageSetpoint);
                Assert.Equal("60", vm.AcFrequencySetpoint);

                vm.PsuVoltageSetpoint = "24";
                vm.PsuCurrentLimit = "5";
                await vm.ToggleSupplyCommand.ExecuteAsync("psu");
                Assert.True(hw.MockState.PowerSupplyOutputOn);

                // 实测与设定不一致时给出偏差提示。
                hw.MockState.PowerSupplyVoltageSetpoint = 18.0;
                await vm.ReadSupplyCommand.ExecuteAsync(null);
                Assert.True(vm.HasPsuDeviation);
                Assert.Contains("24.0", vm.PsuDeviationText);
                Assert.Contains("18.00", vm.PsuDeviationText);

                // 选择 1 秒自动断电后，输出到时应自动关闭并提示。
                vm.SelectedSupplyAutoOff = vm.SupplyAutoOffOptions.Single(o => o.Seconds == 1);
                Assert.True(hw.MockState.PowerSupplyOutputOn);
                await WaitUntilAsync(() => !hw.MockState.PowerSupplyOutputOn, TimeSpan.FromSeconds(3));
                Assert.Equal(DebugNoticeSeverity.Warning, vm.DebugNoticeSeverity);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task PressureDiagnostics_ReadInfo_AndConfirmZeroCalibration()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                await vm.ReadPressureInfoCommand.ExecuteAsync(null);
                Assert.True(vm.HasPressureInfo);
                Assert.Contains("DPG_", vm.PressureInfoText);

                Assert.False(vm.IsPressureZeroConfirmVisible);
                vm.ArmPressureZeroCommand.Execute(null);
                Assert.True(vm.IsPressureZeroConfirmVisible);

                await vm.ConfirmPressureZeroCommand.ExecuteAsync(null);
                Assert.False(vm.IsPressureZeroConfirmVisible);
                Assert.True(vm.HasPressureZeroResult);
                Assert.Contains("完成", vm.PressureZeroResultText);
                Assert.Equal(DebugNoticeSeverity.Success, vm.DebugNoticeSeverity);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task TrendAndSession_CaptureSamples_ExportCsv_AndReset()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                await vm.PollAllInstrumentsOnceAsync();
                Assert.Single(vm.TrendValues);
                Assert.Contains("点数", vm.TrendStatsText);

                var tempMetric = vm.TrendMetrics.Single(m => m.Key == "temperature");
                vm.SelectedTrendMetric = tempMetric;
                Assert.Single(vm.TrendValues);
                Assert.InRange(vm.TrendValues[0], -50, 100);

                string trendCsv = vm.BuildTrendCsv();
                Assert.Contains("Time,Pressure_kPa,Temperature_C", trendCsv);
                Assert.True(trendCsv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length >= 2);

                vm.IsSessionRecording = true;
                Assert.Contains("录制", vm.SessionSummaryText);
                vm.ApplySupplyPresetCommand.Execute("psu24");
                await vm.PollAllInstrumentsOnceAsync();
                string sessionCsv = vm.BuildSessionCsv();
                Assert.Contains("Time,Kind,Detail", sessionCsv);
                Assert.Contains("EVENT", sessionCsv);
                Assert.Contains("SAMPLE", sessionCsv);
                Assert.Contains("psu24", sessionCsv);
                Assert.True(vm.HasSessionEntries);

                vm.IsSessionRecording = false;
                Assert.Contains("停止", vm.BuildSessionCsv());
                vm.ClearSessionCommand.Execute(null);
                Assert.False(vm.HasSessionEntries);
                vm.ClearTrendCommand.Execute(null);
                Assert.Empty(vm.TrendValues);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task IoFunctionTest_TogglesByFunctionName_AndKeepsSupplyInterlock()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                Assert.Equal(10, vm.IoFunctionItems.Count);
                var green = vm.IoFunctionItems.Single(x => x.Key == "GreenLight");
                Assert.Contains("Y6", green.DisplayText);
                Assert.False(green.IsOn);

                await vm.ToggleIoFunctionCommand.ExecuteAsync("GreenLight");
                Assert.True(hw.MockState.IsOutputOn(6));
                Assert.True(green.IsOn);
                await vm.ToggleIoFunctionCommand.ExecuteAsync("GreenLight");
                Assert.False(hw.MockState.IsOutputOn(6));
                Assert.False(green.IsOn);

                await vm.ToggleIoFunctionCommand.ExecuteAsync("DcSupply");
                Assert.True(hw.MockState.IsOutputOn(1));
                await vm.ToggleIoFunctionCommand.ExecuteAsync("AcSupply");
                Assert.True(hw.MockState.IsOutputOn(2));
                Assert.False(hw.MockState.IsOutputOn(1));
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task SiteInfoText_ContainsDevicesSerialAndReadings()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                await vm.PollAllInstrumentsOnceAsync();
                string text = vm.BuildSiteInfoText();
                Assert.Contains("IO板卡", text);
                Assert.Contains("218A", text);
                Assert.Contains("BDSWL", text);
                Assert.Contains("ZWD415", text);
                Assert.Contains("PSU", text);
                Assert.Contains("HEC-1110", text);
                Assert.Contains("COM", text);
                Assert.Contains("X1=", text);
                Assert.Contains("Y1=", text);
                Assert.NotNull(vm.CopySiteInfoCommand);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    [Fact]
    public Task EnhancedUi_IsBoundAndFitsPageWidth()
        => _ui.RunAsync(async () =>
        {
            var (hw, vm) = await CreateReadyAsync();
            await using var _ = hw;
            try
            {
                await vm.PollAllInstrumentsOnceAsync();
                var page = CreateLaidOutPage(vm);
                foreach (string name in new[]
                         {
                             "DeviceConnectionCard", "DeviceConnectionsList", "BtnCopySiteInfo",
                             "IoFunctionList", "InputEventsList", "BtnExportInputEvents", "BtnClearInputEvents",
                             "SupplyAutoOffBox", "BtnPresetPsu24", "BtnPresetAc22050", "PsuDeviationText", "AcDeviationText",
                             "BtnPressureInfo", "BtnPressureZero", "PressureZeroConfirmPanel",
                             "TrendSessionCard", "TrendMetricBox", "DebugTrendChart", "TrendStatsText",
                             "BtnExportTrendCsv", "BtnClearTrend", "BtnSessionRecording",
                             "BtnExportSessionCsv", "BtnClearSession"
                         })
                {
                    Assert.NotNull(page.FindName(name));
                }

                Assert.Equal(6, Assert.IsType<ItemsControl>(page.FindName("DeviceConnectionsList")).Items.Count);
                Assert.Equal(10, Assert.IsType<ItemsControl>(page.FindName("IoFunctionList")).Items.Count);
                Assert.Equal(13, Assert.IsType<ComboBox>(page.FindName("TrendMetricBox")).Items.Count);

                var chart = Assert.IsType<DebugTrendChart>(page.FindName("DebugTrendChart"));
                Assert.Same(vm.TrendValues, chart.Values);
                Assert.NotNull(Assert.IsType<System.Windows.Shapes.Path>(chart.FindName("TrendLine")).Data);

                var deviceCard = Assert.IsType<Border>(page.FindName("DeviceConnectionCard"));
                var trendCard = Assert.IsType<Border>(page.FindName("TrendSessionCard"));
                Assert.True(deviceCard.ActualWidth > 0 && deviceCard.ActualWidth <= 1360 + 0.5);
                Assert.True(trendCard.ActualWidth > 0 && trendCard.ActualWidth <= 1360 + 0.5);

                var sessionToggle = Assert.IsType<ToggleButton>(page.FindName("BtnSessionRecording"));
                sessionToggle.IsChecked = true;
                Assert.True(vm.IsSessionRecording);
                sessionToggle.IsChecked = false;
                Assert.False(vm.IsSessionRecording);

                var presetButton = Assert.IsType<Button>(page.FindName("BtnPresetPsu24"));
                Assert.Same(vm.ApplySupplyPresetCommand, presetButton.Command);
                Assert.Equal("psu24", presetButton.CommandParameter);
                var readButton = Assert.IsType<Button>(page.FindName("BtnReadSupply"));
                Assert.NotNull(readButton.Command);
                Assert.Same(vm.CopySiteInfoCommand, Assert.IsType<Button>(page.FindName("BtnCopySiteInfo")).Command);
                Assert.Same(vm.ExportInputEventsCsvCommand, Assert.IsType<Button>(page.FindName("BtnExportInputEvents")).Command);
                Assert.Same(vm.ExportTrendCsvCommand, Assert.IsType<Button>(page.FindName("BtnExportTrendCsv")).Command);
                Assert.Same(vm.ExportSessionCsvCommand, Assert.IsType<Button>(page.FindName("BtnExportSessionCsv")).Command);
                Assert.Same(vm.ReadPressureInfoCommand, Assert.IsType<Button>(page.FindName("BtnPressureInfo")).Command);
                Assert.Same(vm.ArmPressureZeroCommand, Assert.IsType<Button>(page.FindName("BtnPressureZero")).Command);
            }
            finally
            {
                await vm.CleanupAsync();
            }
        });

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Condition not met within {timeout.TotalSeconds:0.#}s.");
            await Task.Delay(20);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
