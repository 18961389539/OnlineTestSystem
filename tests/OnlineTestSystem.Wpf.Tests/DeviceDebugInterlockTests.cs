using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页直流/交流供电输出（默认 Y1/Y2）：标签与互锁（一路 ON 时另一路自动 OFF）。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugInterlockTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugInterlockTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_interlock_{Guid.NewGuid():N}");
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
    public Task DcAcSupplyOutputs_AreLabelledAndInterlocked()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            await repo.SaveRuntimeSettingsAsync(settings);

            await using var hw = new HardwareManager();
            var vm = new DeviceDebugViewModel(hw, repo);
            await vm.InitializeAsync();

            Assert.True(vm.IsIoConnected);
            Assert.Equal($"Y1 {Loc.T("IoFuncDcSupply", "DC")}", vm.Channel1Label);
            Assert.Equal($"Y2 {Loc.T("IoFuncAcSupply", "AC")}", vm.Channel2Label);

            // 打开 Y1（直流）
            await vm.ToggleChannelCommand.ExecuteAsync("1");
            Assert.True(hw.MockState.IsOutputOn(1));
            Assert.False(hw.MockState.IsOutputOn(2));
            Assert.Equal(DebugChannelState.On, vm.Channel1State);
            Assert.Equal(DebugChannelState.Off, vm.Channel2State);

            // 打开 Y2（交流）时，Y1 自动切换至 OFF
            await vm.ToggleChannelCommand.ExecuteAsync("2");
            Assert.False(hw.MockState.IsOutputOn(1));
            Assert.True(hw.MockState.IsOutputOn(2));
            Assert.Equal(DebugChannelState.Off, vm.Channel1State);
            Assert.Equal(DebugChannelState.On, vm.Channel2State);

            // 再打开 Y1（直流）时，Y2 自动切换至 OFF
            await vm.ToggleChannelCommand.ExecuteAsync("1");
            Assert.True(hw.MockState.IsOutputOn(1));
            Assert.False(hw.MockState.IsOutputOn(2));
            Assert.Equal(DebugChannelState.On, vm.Channel1State);
            Assert.Equal(DebugChannelState.Off, vm.Channel2State);

            // 非互锁通道不影响 Y1/Y2
            await vm.ToggleChannelCommand.ExecuteAsync("3");
            Assert.True(hw.MockState.IsOutputOn(1));
            Assert.False(hw.MockState.IsOutputOn(2));
            Assert.True(hw.MockState.IsOutputOn(3));

            // 关闭当前 ON 的 Y1 不会顺带打开 Y2
            await vm.ToggleChannelCommand.ExecuteAsync("1");
            Assert.False(hw.MockState.IsOutputOn(1));
            Assert.False(hw.MockState.IsOutputOn(2));
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
