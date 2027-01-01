using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 设备调试页：IO 板卡已连接时不再显示「连接板卡」按钮，仅在未连接时显示以便重连。
/// </summary>
[Collection(WpfCollection.Name)]
public class DeviceDebugLinkCardVisibilityTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public DeviceDebugLinkCardVisibilityTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_debug_link_{Guid.NewGuid():N}");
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
    public Task LinkCardButton_HiddenWhenIoConnected_ShownWhenDisconnected()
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

            var page = new DeviceDebugPageView();
            page.BindViewModel(vm);
            page.Measure(new Size(1360, 820));
            page.Arrange(new Rect(0, 0, 1360, 820));
            page.UpdateLayout();

            var linkButton = Assert.IsType<Button>(page.FindName("BtnLinkCard"));
            Assert.Equal(Visibility.Collapsed, linkButton.Visibility);

            // 掉线/未连接时必须重新出现，现场才能再次点「连接板卡」。
            vm.IsIoConnected = false;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, linkButton.Visibility);

            vm.IsIoConnected = true;
            page.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, linkButton.Visibility);

            await vm.CleanupAsync();
        });

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
