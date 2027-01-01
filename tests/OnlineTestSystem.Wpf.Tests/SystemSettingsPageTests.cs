using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Configuration;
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
            var maintenancePanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "MaintenanceCategoryPanel");

            // 单机模式移除了「安全与权限」分类（账号/口令/权限已删除），剩 4 个分类。
            Assert.Equal(4, categoryList.Items.Count);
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
            Assert.Equal("6 / 6", vm.ReadyDevicesFractionText);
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
            Assert.EndsWith("/ 5", vm.ReadyDevicesFractionText);
        });

    [Fact]
    public Task ValidatePortSettings_AllowsCom2SharedByIoAndElectric_WithTrackedCommunicationConfig()
        => _ui.RunAsync(async () =>
        {
            // 仓库 communication.json 把 4I4D（从站 1）与 ZWD415（从站 2）都放在 COM2@9600：
            // 设置页校验必须允许这条共用总线，但 218A 等不兼容设备重复占用 COM2 仍要拦截。
            var sharedConfig = CommunicationConfigLoader.Parse("""
            {
              "devices": {
                "4I4D":   { "port": "COM2", "baudRate": 9600, "stopBits": "One", "slaveAddress": 1 },
                "ZWD415": { "port": "COM2", "baudRate": 9600, "stopBits": "One", "slaveAddress": 2 }
              }
            }
            """);
            var hardware = new HardwareManager { CommunicationConfig = sharedConfig };
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo, hardware);
            await vm.LoadAsync();

            vm.UseMockHardware = false;
            vm.Com4I4D = "COM2";
            vm.ComZWD415 = "COM2";
            vm.Com218A = "COM6";
            vm.ComPowerSupply = "COM5";
            vm.ComAcPowerSource = "COM3";
            vm.EnableTempHumiSensor = false;
            vm.EnablePowerSupply = true;
            vm.EnableAcPowerSource = true;

            Assert.True(vm.ValidatePortSettings(out var error), error);
            Assert.Equal(string.Empty, error);

            vm.Com218A = "COM2";
            Assert.False(vm.ValidatePortSettings(out error));
            Assert.Contains("218A", error);
        });

    [Fact]
    public Task VoltageSettings_LoadSaveAndValidate_UsingLegacyGlobalVoltageFields()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            // 旧版默认值：RATEVOLTAGE=220V、VolDiffer=5V、DCVCompensation=0、DCVDecimalPlaces=3
            Assert.Equal(220, vm.TestVoltage);
            Assert.Equal(5, vm.VoltageDifferenceLimitV);
            Assert.Equal(0, vm.DcVoltageCompensation);
            Assert.Equal(3, vm.DcVoltageDecimalPlaces);
            Assert.True(vm.ValidateVoltageSettings(out _));
            Assert.False(vm.IsDirty);

            // 校验：试验电压 > 0、阈值非负、补偿有限、小数位 0~6
            vm.TestVoltage = 0;
            Assert.False(vm.ValidateVoltageSettings(out _));
            Assert.False(await vm.SaveAsync());
            vm.TestVoltage = 230;

            vm.VoltageDifferenceLimitV = -1;
            Assert.False(vm.ValidateVoltageSettings(out _));
            vm.VoltageDifferenceLimitV = 8;

            vm.DcVoltageCompensation = double.NaN;
            Assert.False(vm.ValidateVoltageSettings(out _));
            vm.DcVoltageCompensation = -0.5;

            vm.DcVoltageDecimalPlaces = 7;
            Assert.False(vm.ValidateVoltageSettings(out _));
            vm.DcVoltageDecimalPlaces = 2;

            vm.UseMockHardware = true;
            Assert.True(await vm.SaveAsync());

            var saved = await repo.GetRuntimeSettingsAsync();
            Assert.Equal(230, saved.TestVoltage);
            Assert.Equal(8, saved.VoltageDifferenceLimitV);
            Assert.Equal(-0.5, saved.DcVoltageCompensation);
            Assert.Equal(2, saved.DcVoltageDecimalPlaces);

            var reloaded = new SystemSettingsViewModel(repo);
            await reloaded.LoadAsync();
            Assert.Equal(230, reloaded.TestVoltage);
            Assert.Equal(8, reloaded.VoltageDifferenceLimitV);
            Assert.Equal(-0.5, reloaded.DcVoltageCompensation);
            Assert.Equal(2, reloaded.DcVoltageDecimalPlaces);
        });

    [Fact]
    public Task StandbyProductDetectionSwitch_DefaultsOff_PersistsAndReloads()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.False(vm.EnableStandbyProductDetection);
            Assert.False(vm.IsDirty);

            vm.EnableStandbyProductDetection = true;
            Assert.True(vm.IsDirty);

            vm.UseMockHardware = true;
            Assert.True(await vm.SaveAsync());

            var saved = await repo.GetRuntimeSettingsAsync();
            Assert.True(saved.EnableStandbyProductDetection);

            var reloaded = new SystemSettingsViewModel(repo);
            await reloaded.LoadAsync();
            Assert.True(reloaded.EnableStandbyProductDetection);
        });

    [Fact]
    public Task VoltageSettingsSection_IsRenderedInDevicesCategory()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();

            var boxes = Descendants(page).OfType<TextBox>()
                .Where(box => System.Windows.Data.BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path
                    is nameof(SystemSettingsViewModel.TestVoltage)
                       or nameof(SystemSettingsViewModel.VoltageDifferenceLimitV)
                       or nameof(SystemSettingsViewModel.DcVoltageCompensation)
                       or nameof(SystemSettingsViewModel.DcVoltageDecimalPlaces))
                .ToList();
            Assert.Equal(4, boxes.Count);
            Assert.All(boxes, box => Assert.Equal(Visibility.Visible, box.Visibility));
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
