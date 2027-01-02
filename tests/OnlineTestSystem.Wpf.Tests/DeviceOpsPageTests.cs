using System.Windows;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class DeviceOpsPageTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Page_LoadsWithSixDeviceCards()
        => ui.RunAsync(async () =>
        {
            await using var hardware = new HardwareManager();
            await hardware.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);
            var engine = new TestEngine(hardware.IO, hardware.Pressure, hardware.Electric, hardware.TempHumi, hardware.PowerSupply, hardware.AcPowerSource);

            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var monitor = new DeviceHealthMonitor(hardware, engine, repo);
            var backup = new DatabaseBackupService(factory);
            var config = new ConfigPackageService(factory);
            var diagnostics = new DiagnosticsExporter(repo, config, backup);

            using var viewModel = new DeviceOpsViewModel(repo, hardware, engine, monitor, backup, diagnostics);
            var page = new DeviceOpsPageView();
            page.Bind(viewModel);

            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            Assert.Equal(6, viewModel.Devices.Count);
            Assert.False(viewModel.IsTesting);
            Assert.All(viewModel.Devices, device =>
            {
                Assert.True(device.IsConnected);
                Assert.False(string.IsNullOrWhiteSpace(device.StatusText));
            });

            await monitor.DisposeAsync();
        });

    [Fact]
    public Task LogFilter_FiltersByLevelAndKeyword()
        => ui.RunAsync(async () =>
        {
            await using var hardware = new HardwareManager();
            var engine = new TestEngine(hardware.IO, hardware.Pressure, hardware.Electric, hardware.TempHumi, hardware.PowerSupply, hardware.AcPowerSource);
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var monitor = new DeviceHealthMonitor(hardware, engine, repo);
            var backup = new DatabaseBackupService(factory);
            var config = new ConfigPackageService(factory);
            var diagnostics = new DiagnosticsExporter(repo, config, backup);

            using var viewModel = new DeviceOpsViewModel(repo, hardware, engine, monitor, backup, diagnostics);
            viewModel.LogText = "[INF] alpha started\n[ERR] beta failed\n[WRN] alpha warning";

            viewModel.SelectedLogLevel = viewModel.LogLevels.Single(x => x.Value == "ERROR");
            Assert.Contains("beta failed", viewModel.FilteredLogText);
            Assert.DoesNotContain("alpha", viewModel.FilteredLogText);

            viewModel.SelectedLogLevel = viewModel.LogLevels.Single(x => x.Value == "ALL");
            viewModel.LogKeyword = "ALPHA";
            Assert.Contains("alpha started", viewModel.FilteredLogText);
            Assert.Contains("alpha warning", viewModel.FilteredLogText);
            Assert.DoesNotContain("beta", viewModel.FilteredLogText);

            await monitor.DisposeAsync();
        });

    /// <summary>页面冒烟测试不落库：工厂只用于构造服务，不打开连接。</summary>
    private sealed class InMemoryDbFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options;

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
