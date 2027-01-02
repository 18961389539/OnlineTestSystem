using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页温湿度状态：BDSWL 为常驻设备，始终参与连接；状态跟随真实连接/探测结果，
/// 手动读取不依赖配方是否启用环境仪表。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugEnvironmentStatusTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugEnvironmentStatusTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_env_{Guid.NewGuid():N}");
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
    public Task ResidentTempHumi_ConnectedEvenWhenRecipeDisablesEnvironmentSensor()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            await repo.SaveRuntimeSettingsAsync(settings);

            await using var hw = new HardwareManager();
            var vm = new DeviceDebugViewModel(hw, repo);
            await vm.InitializeAsync();

            Assert.True(hw.TempHumi.IsConnected);
            Assert.True(vm.IsEnvironmentConnected);
            var bdswl = Assert.Single(vm.DeviceStatusItems, item => item.Name == "BDSWL");
            Assert.True(bdswl.IsOk);
            Assert.False(bdswl.IsDisabled);
            string neverRead = vm.EnvironmentLastReadText;

            await vm.ReadTempHumiCommand.ExecuteAsync(null);

            Assert.NotEqual(neverRead, vm.EnvironmentLastReadText);
            Assert.False(string.IsNullOrWhiteSpace(vm.Temperature));
            Assert.False(string.IsNullOrWhiteSpace(vm.Humidity));
            Assert.False(string.IsNullOrWhiteSpace(vm.AtmosphericPressure));
            await vm.CleanupAsync();
        });

    [Fact]
    public Task TempHumiRead_ReturnsValuesWithRecipeRequiringEnvironment()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var settings = await repo.GetRuntimeSettingsAsync();
            settings.UseMockHardware = true;
            await repo.SaveRuntimeSettingsAsync(settings);
            var model = await repo.GetActiveModelAsync();
            model.EnvironmentRequirementMode = OnlineTestSystem.Core.Models.EnvironmentRequirement.RequireMeasured;
            await repo.SaveOrUpdateModelAsync(model);

            await using var hw = new HardwareManager();
            var vm = new DeviceDebugViewModel(hw, repo);
            await vm.InitializeAsync();

            Assert.True(hw.TempHumi.IsConnected);
            Assert.True(vm.IsEnvironmentConnected);
            string neverRead = vm.EnvironmentLastReadText;

            await vm.ReadTempHumiCommand.ExecuteAsync(null);

            Assert.True(vm.IsEnvironmentConnected);
            Assert.NotEqual(neverRead, vm.EnvironmentLastReadText);
            Assert.False(string.IsNullOrWhiteSpace(vm.Temperature));
            Assert.False(string.IsNullOrWhiteSpace(vm.Humidity));
            Assert.False(string.IsNullOrWhiteSpace(vm.AtmosphericPressure));
            await vm.CleanupAsync();
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
