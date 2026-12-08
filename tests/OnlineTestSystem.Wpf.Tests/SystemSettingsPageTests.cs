using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class SystemSettingsPageTests : IDisposable
{
    private readonly WpfDispatcherFixture _ui;
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;

    public SystemSettingsPageTests(WpfDispatcherFixture ui)
    {
        _ui = ui;
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_sys_page_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "sys.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();
    }

    [Fact]
    public Task Page_UsesThreePaneCategoryLayoutAndSwitchesCategoriesWithoutDirtying()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();

            var categoryList = Descendants(page).OfType<ListBox>().Single(x => x.Name == "CategoryList");
            var devicesPanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "DevicesCategoryPanel");
            var appearancePanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "AppearanceCategoryPanel");
            var printingPanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "PrintingCategoryPanel");
            var securityPanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "SecurityCategoryPanel");
            var maintenancePanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "MaintenanceCategoryPanel");

            Assert.Equal(5, categoryList.Items.Count);
            Assert.Equal(0, vm.SelectedCategoryIndex);
            Assert.Equal(Visibility.Visible, devicesPanel.Visibility);
            Assert.Equal(Visibility.Collapsed, appearancePanel.Visibility);
            Assert.False(vm.IsDirty);

            var navBounds = categoryList.TransformToAncestor(page).TransformBounds(new Rect(categoryList.RenderSize));
            var detailBounds = devicesPanel.TransformToAncestor(page).TransformBounds(new Rect(devicesPanel.RenderSize));
            Assert.True(detailBounds.Left >= navBounds.Right);

            categoryList.SelectedIndex = 1;
            page.UpdateLayout();
            Assert.Equal(Visibility.Collapsed, devicesPanel.Visibility);
            Assert.Equal(Visibility.Visible, appearancePanel.Visibility);
            Assert.False(vm.IsDirty);

            categoryList.SelectedIndex = 2;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, printingPanel.Visibility);

            categoryList.SelectedIndex = 3;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, securityPanel.Visibility);

            categoryList.SelectedIndex = 4;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, maintenancePanel.Visibility);
            Assert.False(vm.IsDirty);
        });

    [Fact]
    public Task OverviewDiagnostics_ReactToMockSensorAndLocalizationWithoutDirtying()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.False(vm.IsDirty);
            vm.RefreshLocalizedText();
            Assert.False(vm.IsDirty);

            vm.UseMockHardware = true;
            Assert.Equal("Mock", vm.PortOverviewState);
            Assert.Equal("4 / 4", vm.ReadyDevicesFractionText);
            Assert.Equal(100, vm.ReadyDevicesRatio);
            Assert.False(vm.HasDevicesIssue);

            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(920, 494));
            page.Arrange(new Rect(0, 0, 920, 494));
            page.UpdateLayout();

            var realPanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "RealPortPanel");
            var mockPanel = Descendants(page).OfType<Border>().Single(x => x.Name == "MockPortPanel");
            Assert.Equal(Visibility.Collapsed, realPanel.Visibility);
            Assert.Equal(Visibility.Visible, mockPanel.Visibility);

            vm.UseMockHardware = false;
            vm.EnableTempHumiSensor = false;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, realPanel.Visibility);
            Assert.Equal(Visibility.Collapsed, mockPanel.Visibility);
            Assert.EndsWith("/ 3", vm.ReadyDevicesFractionText);
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep) continue;
            yield return dep;
            foreach (var nested in Descendants(dep)) yield return nested;
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
        GC.SuppressFinalize(this);
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
