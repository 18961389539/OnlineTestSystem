using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Configuration;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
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
            var panels = new[]
            {
                Descendants(page).OfType<StackPanel>().Single(x => x.Name == "ModeCategoryPanel"),
                Descendants(page).OfType<StackPanel>().Single(x => x.Name == "PortsCategoryPanel"),
                Descendants(page).OfType<StackPanel>().Single(x => x.Name == "PowerCategoryPanel"),
                Descendants(page).OfType<StackPanel>().Single(x => x.Name == "AppearanceCategoryPanel"),
                Descendants(page).OfType<StackPanel>().Single(x => x.Name == "PrintingCategoryPanel"),
                Descendants(page).OfType<StackPanel>().Single(x => x.Name == "MaintenanceCategoryPanel")
            };

            // 6 个分类：运行模式 / 设备与串口 / 电压与 IO / 界面与交互 / 报告与打印 / 配置维护。
            Assert.Equal(6, categoryList.Items.Count);
            Assert.Equal(0, vm.SelectedCategoryIndex);
            Assert.Equal(Visibility.Visible, panels[0].Visibility);
            Assert.All(panels.Skip(1), p => Assert.Equal(Visibility.Collapsed, p.Visibility));
            Assert.False(vm.IsDirty);

            var navBounds = categoryList.TransformToAncestor(page).TransformBounds(new Rect(categoryList.RenderSize));
            var detailBounds = panels[0].TransformToAncestor(page).TransformBounds(new Rect(panels[0].RenderSize));
            Assert.True(detailBounds.Left >= navBounds.Right);

            for (int index = 1; index < panels.Length; index++)
            {
                categoryList.SelectedIndex = index;
                page.UpdateLayout();
                Assert.Equal(index, vm.SelectedCategoryIndex);
                for (int other = 0; other < panels.Length; other++)
                {
                    Assert.Equal(other == index ? Visibility.Visible : Visibility.Collapsed, panels[other].Visibility);
                }
                Assert.False(vm.IsDirty);
            }
        });

    [Fact]
    public Task OverviewDiagnostics_ReactToSensorAndLocalizationWithoutDirtying()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.False(vm.IsDirty);
            vm.RefreshLocalizedText();
            Assert.False(vm.IsDirty);

            // 设备分母固定为 6 台常驻设备（含温湿度气压传感器 BDSWL），没有全局启用开关。
            Assert.EndsWith("/ 6", vm.ReadyDevicesFractionText);

            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(920, 494));
            page.Arrange(new Rect(0, 0, 920, 494));
            page.UpdateLayout();

            var realPanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "RealPortPanel");
            Assert.Equal(Visibility.Visible, realPanel.Visibility);
            Assert.DoesNotContain(Descendants(page), x => x is FrameworkElement { Name: "MockPortPanel" });
            Assert.EndsWith("/ 6", vm.ReadyDevicesFractionText);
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

            vm.Com4I4D = "COM2";
            vm.ComZWD415 = "COM2";
            vm.Com218A = "COM6";
            vm.ComPowerSupply = "COM5";
            vm.ComAcPowerSource = "COM3";

            Assert.True(vm.ValidatePortSettings(out var error), error);
            Assert.Equal(string.Empty, error);

            vm.Com218A = "COM2";
            Assert.False(vm.ValidatePortSettings(out error));
            Assert.Contains("218A", error);
        });

    [Fact]
    public Task PortRefresh_DoesNotClearBoundPortFields_AndSavePersistsSelectedPorts()
        => _ui.RunAsync(async () =>
        {
            // 回归：串口卡片下拉框双向绑定到 Com* 字段时，刷新/重扫串口若 Clear AvailablePorts，
            // WPF 会把空值回写到 VM，界面全部变成“未配置”，保存时报“IO板卡：串口未配置”。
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
            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();
            vm.SelectedCategoryIndex = 1;
            page.UpdateLayout();

            vm.Com4I4D = "COM2";
            vm.ComZWD415 = "COM2";
            vm.Com218A = "COM6";
            vm.ComDwsp = "COM4";
            vm.ComPowerSupply = "COM5";
            vm.ComAcPowerSource = "COM3";
            page.UpdateLayout();
            Assert.True(vm.ValidatePortSettings(out var error), error);

            // 窗口重新激活（静默重扫）、手动刷新串口、再次进入页面都不应改动已选端口
            vm.RefreshPortScanSilently();
            page.UpdateLayout();
            vm.RefreshPortsCommand.Execute(null);
            page.UpdateLayout();
            await vm.RefreshOnActivatedAsync();
            page.UpdateLayout();

            Assert.Equal("COM2", vm.Com4I4D);
            Assert.Equal("COM2", vm.ComZWD415);
            Assert.Equal("COM6", vm.Com218A);
            Assert.Equal("COM4", vm.ComDwsp);
            Assert.Equal("COM5", vm.ComPowerSupply);
            Assert.Equal("COM3", vm.ComAcPowerSource);
            Assert.NotEqual("✗ 未配置", vm.Com4I4DStatus.Text);
            Assert.Null(vm.ValidateAll());

            Assert.True(await vm.SaveAsync());
            var saved = await repo.GetRuntimeSettingsAsync();
            Assert.Equal("COM2", saved.Com4I4D);
            Assert.Equal("COM2", saved.ComZWD415);
            Assert.Equal("COM6", saved.Com218A);
            Assert.Equal("COM4", saved.ComDwsp);
            Assert.Equal("COM5", saved.ComPowerSupply);
            Assert.Equal("COM3", saved.ComAcPowerSource);
        });

    [Fact]
    public Task PortComboBox_BindsEditableText_SoTypedComPortIsSavedAndSurvivesRefresh()
        => _ui.RunAsync(async () =>
        {
            // 回归：手动输入不在下拉候选里的串口（如 COM9）也必须回写 VM，不能被判成“串口未配置”。
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();
            vm.SelectedCategoryIndex = 1;
            page.UpdateLayout();

            var ioCombo = VisualDescendants(page).OfType<ComboBox>().Single(c =>
                BindingOperations.GetBinding(c, ComboBox.TextProperty)?.Path.Path == nameof(SystemSettingsViewModel.Com4I4D));

            ioCombo.Text = "COM9";
            Assert.Equal("COM9", vm.Com4I4D);
            Assert.Null(vm.ValidateAll());

            vm.RefreshPortScanSilently();
            page.UpdateLayout();
            Assert.Equal("COM9", vm.Com4I4D);
            Assert.Equal("COM9", ioCombo.Text);

            // 从下拉列表选择候选端口同样回写
            ioCombo.SelectedItem = "COM5";
            Assert.Equal("COM5", vm.Com4I4D);
            Assert.Equal("COM5", ioCombo.Text);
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

            var powerPanel = Descendants(page).OfType<StackPanel>().Single(x => x.Name == "PowerCategoryPanel");
            vm.SelectedCategoryIndex = 2;
            page.UpdateLayout();
            Assert.Equal(Visibility.Visible, powerPanel.Visibility);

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

    [Fact]
    public Task ValidateAll_ReturnsOffendingSectionAndField_AndFailedSaveDoesNotPersist()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            string originalIoJson = (await repo.GetRuntimeSettingsAsync()).IoChannelMapJson;

            // IO 通道重复：指向后出现的字段（红灯 Y7 改成 Y6，与绿灯冲突）
            vm.IoRedLightChannel = 6;
            var ioIssue = vm.ValidateAll();
            Assert.NotNull(ioIssue);
            Assert.Equal(SectionKeys.SystemIoMap, ioIssue!.SectionKey);
            Assert.Equal(nameof(SystemSettingsViewModel.IoRedLightChannel), ioIssue.Field);
            Assert.True(vm.HasIoChannelConflict);
            Assert.True(vm.IsIoRedLightConflict);
            Assert.True(vm.IsIoGreenLightConflict);
            Assert.False(vm.IsIoBuzzerConflict);

            Assert.False(await vm.SaveAsync());
            Assert.Equal(ioIssue.Field, vm.LastValidationIssue?.Field);
            Assert.True(vm.IsDirty);
            Assert.Equal(originalIoJson, (await repo.GetRuntimeSettingsAsync()).IoChannelMapJson);

            // 恢复默认映射后冲突消失，改为校验电压
            vm.ResetIoChannelMappingCommand.Execute(null);
            Assert.False(vm.HasIoChannelConflict);
            vm.TestVoltage = 0;
            var voltageIssue = vm.ValidateAll();
            Assert.NotNull(voltageIssue);
            Assert.Equal(SectionKeys.SystemVoltage, voltageIssue!.SectionKey);
            Assert.Equal(nameof(SystemSettingsViewModel.TestVoltage), voltageIssue.Field);

            // 电压修好后轮到串口：空串口指向对应下拉字段
            vm.TestVoltage = 220;
            vm.Com4I4D = string.Empty;
            var portIssue = vm.ValidateAll();
            Assert.NotNull(portIssue);
            Assert.Equal(SectionKeys.SystemPorts, portIssue!.SectionKey);
            Assert.Equal(nameof(SystemSettingsViewModel.Com4I4D), portIssue.Field);

            // 修好串口后全量校验通过
            vm.Com4I4D = "COM1";
            Assert.Null(vm.ValidateAll());
        });

    [Fact]
    public Task IoChannelConflict_ResetsToDefaults_AndCleanResetDoesNotDirty()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            // 未改动时点恢复默认不应把页面置脏
            vm.ResetIoChannelMappingCommand.Execute(null);
            Assert.False(vm.IsDirty);
            Assert.Equal(9, vm.IoEtaCylinder2Channel);
            Assert.Equal(8, vm.IoBuzzerChannel);

            vm.IoLeftStartChannel = 1; // 与急停 X1 冲突
            Assert.True(vm.HasIoChannelConflict);
            Assert.True(vm.IsIoLeftStartConflict);
            Assert.True(vm.IsIoEmergencyStopConflict);
            Assert.Contains("X1", vm.IoChannelConflictMessage);

            vm.ResetIoChannelMappingCommand.Execute(null);
            Assert.False(vm.HasIoChannelConflict);
            Assert.Equal(1, vm.IoEmergencyStopChannel);
            Assert.Equal(2, vm.IoLeftStartChannel);
            Assert.Equal(3, vm.IoRightStartChannel);
        });

    [Fact]
    public Task DirtyState_DisablesConfigPackageButtons_AndShowsBlockedHint()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();

            vm.SelectedCategoryIndex = 5;
            page.UpdateLayout();

            var maintenancePanel = VisualDescendants(page).OfType<StackPanel>()
                .Single(x => x.Name == "MaintenanceCategoryPanel");
            var packageButtons = VisualDescendants(maintenancePanel).OfType<Button>().ToList();
            // 配置维护分类下只有导出与导入两个按钮
            Assert.Equal(2, packageButtons.Count);
            Assert.All(packageButtons, b => Assert.True(b.IsEnabled));

            vm.TestVoltage = 230;
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            page.UpdateLayout();
            Assert.True(vm.IsDirty);
            Assert.False(vm.CanEditConfigPackage);
            Assert.All(packageButtons, b => Assert.False(b.IsEnabled));

            var hint = VisualDescendants(maintenancePanel).OfType<TextBlock>()
                .Single(t => t.Text == Loc.T("MsgConfigPackageBlockedDirty", "Save or discard unsaved changes before importing or exporting a configuration package."));
            var hintBanner = Assert.IsType<Border>(VisualTreeHelper.GetParent(hint));
            Assert.Equal(Visibility.Visible, hintBanner.Visibility);

            await vm.DiscardChangesAsync();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            page.UpdateLayout();
            Assert.False(vm.IsDirty);
            Assert.True(vm.CanEditConfigPackage);
            Assert.All(packageButtons, b => Assert.True(b.IsEnabled));
            Assert.Equal(Visibility.Collapsed, hintBanner.Visibility);
        });

    [Fact]
    public Task Save_CommitsRuntimeSettingsAndReportProfileAtomically_RollsBackOnFailure()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var reportService = new ProfessionalReportService(_factory);
            var vm = new SystemSettingsViewModel(repo, reportService: reportService);
            await vm.LoadAsync();

            vm.TestVoltage = 235;
            vm.ReportCompanyName = "ACME Labs";
            Assert.True(await vm.SaveAsync());
            Assert.False(vm.IsDirty);
            Assert.Null(vm.LastValidationIssue);
            Assert.Equal(235, (await repo.GetRuntimeSettingsAsync()).TestVoltage);
            Assert.Equal("ACME Labs", (await reportService.GetStationProfileAsync()).CompanyName);

            // 让报告站配置的 UPDATE 失败：运行设置必须一起回滚，不能出现"提示保存失败但一半已写入"。
            await using (var db = _factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TRIGGER fail_profile_update BEFORE UPDATE ON report_station_profile " +
                    "BEGIN SELECT RAISE(ABORT, 'profile update blocked'); END;");
            }

            try
            {
                vm.TestVoltage = 240;
                vm.ReportCompanyName = "Should Roll Back";
                Assert.True(vm.IsDirty);
                Assert.False(await vm.SaveAsync());

                Assert.True(vm.IsDirty);
                Assert.Equal(235, (await repo.GetRuntimeSettingsAsync()).TestVoltage);
                Assert.Equal("ACME Labs", (await reportService.GetStationProfileAsync()).CompanyName);
            }
            finally
            {
                await using var db = _factory.CreateDbContext();
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS fail_profile_update;");
            }
        });

    [Fact]
    public Task SectionKeys_AreRegisteredInPage_AndPrepareSectionSwitchesCategory()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();

            foreach (var key in new[]
                     {
                         SectionKeys.SystemMode, SectionKeys.SystemVoltage, SectionKeys.SystemPorts,
                         SectionKeys.SystemIoMap, SectionKeys.SystemAppearance, SectionKeys.SystemReport,
                         SectionKeys.SystemPrinter, SectionKeys.SystemPackage
                     })
            {
                Assert.True(SectionHighlighter.TryGetSection(key, out var element) && element != null, key);
            }

            Assert.True(page.PrepareSection(SectionKeys.SystemMode));
            Assert.Equal(0, vm.SelectedCategoryIndex);
            Assert.True(page.PrepareSection(SectionKeys.SystemPorts));
            Assert.Equal(1, vm.SelectedCategoryIndex);
            Assert.True(page.PrepareSection(SectionKeys.SystemIoMap));
            Assert.Equal(2, vm.SelectedCategoryIndex);
            Assert.True(page.PrepareSection(SectionKeys.SystemVoltage));
            Assert.Equal(2, vm.SelectedCategoryIndex);
            Assert.True(page.PrepareSection(SectionKeys.SystemAppearance));
            Assert.Equal(3, vm.SelectedCategoryIndex);
            Assert.True(page.PrepareSection(SectionKeys.SystemPrinter));
            Assert.Equal(4, vm.SelectedCategoryIndex);
            Assert.True(page.PrepareSection(SectionKeys.SystemPackage));
            Assert.Equal(5, vm.SelectedCategoryIndex);
            Assert.False(page.PrepareSection("Sys.Unknown"));
            Assert.False(vm.IsDirty);
        });

    [Fact]
    public Task DirtySnapshot_TracksEditsAndReverts_AndCleanSaveSkipsWrite()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.False(vm.IsDirty);
            Assert.False(vm.CanSaveSettings);
            Assert.False(vm.CanDiscardSettings);

            vm.TestVoltage = 230;
            Assert.True(vm.IsDirty);
            Assert.True(vm.CanSaveSettings);
            Assert.True(vm.CanDiscardSettings);
            Assert.False(vm.CanEditConfigPackage);

            // 改回原值后应恢复干净（旧的白名单做法会一直脏）
            vm.TestVoltage = 220;
            Assert.False(vm.IsDirty);
            Assert.False(vm.CanSaveSettings);
            Assert.True(vm.CanEditConfigPackage);

            vm.SelectedLanguage = "en-US";
            Assert.True(vm.IsDirty);
            vm.SelectedLanguage = "zh-CN";
            Assert.False(vm.IsDirty);

            // 无修改时保存不写库、不产生变更
            Assert.True(await vm.SaveAsync());
            Assert.Equal(Loc.T("MsgNoSettingsChanges", "No changes to save."), vm.StatusNotice);
            Assert.Equal(220, (await repo.GetRuntimeSettingsAsync()).TestVoltage);
        });

    [Fact]
    public Task HighRiskChanges_DetectsVoltageStandby_AndClearsAfterSave()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            Assert.Empty(await vm.GetHighRiskChangesAsync());

            vm.TestVoltage = 230;
            vm.EnableStandbyProductDetection = true;
            var changes = await vm.GetHighRiskChangesAsync();
            Assert.Equal(2, changes.Count);
            Assert.Contains(changes, c => c.Contains("220", StringComparison.Ordinal) && c.Contains("230", StringComparison.Ordinal));
            Assert.Contains(changes, c => c.Contains("待机", StringComparison.Ordinal));

            Assert.True(await vm.SaveAsync());
            Assert.Empty(await vm.GetHighRiskChangesAsync());
            Assert.False(vm.IsDirty);

            // 关闭待机自动开测同样是高风险变更
            vm.EnableStandbyProductDetection = false;
            var off = await vm.GetHighRiskChangesAsync();
            Assert.Single(off);
        });

    [Fact]
    public Task ReportLogo_ValidationAndPreview_AndReportGroupsCollapsedByDefault()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            page.Measure(new Size(1260, 750));
            page.Arrange(new Rect(0, 0, 1260, 750));
            page.UpdateLayout();
            vm.SelectedCategoryIndex = 4;
            page.UpdateLayout();

            // 公司抬头 / 报告编号默认展开，选填的设备追溯默认收起
            var expanders = VisualDescendants(page).OfType<Expander>().ToList();
            Assert.Equal(3, expanders.Count);
            Assert.True(expanders[0].IsExpanded);
            Assert.True(expanders[1].IsExpanded);
            Assert.False(expanders[2].IsExpanded);

            string logoPath = Path.Combine(_tempDir, "logo.png");
            await File.WriteAllBytesAsync(logoPath, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            vm.ReportLogoPath = logoPath;
            Assert.True(vm.HasReportLogoPreview);
            Assert.True(vm.HasReportLogoStatus);
            Assert.Null(vm.ValidateAll());

            vm.ReportLogoPath = Path.Combine(_tempDir, "missing.png");
            Assert.False(vm.HasReportLogoPreview);
            var missing = vm.ValidateAll();
            Assert.NotNull(missing);
            Assert.Equal(SectionKeys.SystemReport, missing!.SectionKey);
            Assert.Equal(nameof(SystemSettingsViewModel.ReportLogoPath), missing.Field);
            Assert.False(await vm.SaveAsync());

            string textPath = Path.Combine(_tempDir, "logo.txt");
            await File.WriteAllTextAsync(textPath, "not an image");
            vm.ReportLogoPath = textPath;
            var format = vm.ValidateAll();
            Assert.NotNull(format);
            Assert.Equal(SectionKeys.SystemReport, format!.SectionKey);

            vm.ReportLogoPath = logoPath;
            vm.ClearReportLogoCommand.Execute(null);
            Assert.Equal(string.Empty, vm.ReportLogoPath);
            Assert.False(vm.HasReportLogoPreview);
            Assert.False(vm.HasReportLogoStatus);
            Assert.Null(vm.ValidateAll());
        });

    [Fact]
    public Task PortActionFlags_RespectMockAndBusy_AndTestPortsInMockIsNoOp()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            Assert.False(string.IsNullOrWhiteSpace(vm.LastPortScanText));
            Assert.True(vm.CanAutoDetectPorts);
            Assert.True(vm.CanRefreshPorts);
            Assert.True(vm.CanTestPorts);
            Assert.True(vm.CanEditPorts);

            // 探测/测试进行中：编辑、测试与保存全部禁用
            vm.IsTestingPorts = true;
            Assert.True(vm.IsPortBusy);
            Assert.False(vm.CanEditPorts);
            Assert.False(vm.CanTestPorts);
            Assert.False(vm.CanSaveSettings);
            Assert.False(vm.CanDiscardSettings);
            vm.IsTestingPorts = false;
            Assert.True(vm.CanEditPorts);
            Assert.True(vm.CanTestPorts);
        });

    [Fact]
    public Task RefreshOnActivated_ReloadsWhenClean_AndPreservesEditsWhenDirty()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();

            // 别处修改了数据库（如配置包导入/恢复备份）
            var saved = await repo.GetRuntimeSettingsAsync();
            saved.LabelPrinterName = "OtherPrinter";
            await repo.SaveRuntimeSettingsAsync(saved);

            vm.TestVoltage = 230; // 有未保存修改
            await vm.RefreshOnActivatedAsync();
            Assert.True(vm.IsDirty);
            Assert.Equal(230, vm.TestVoltage);
            Assert.NotEqual("OtherPrinter", vm.LabelPrinterName);

            await vm.DiscardChangesAsync();
            Assert.False(vm.IsDirty);
            Assert.Equal("OtherPrinter", vm.LabelPrinterName);

            var saved2 = await repo.GetRuntimeSettingsAsync();
            saved2.LabelPrinterName = "ActivatedPrinter";
            await repo.SaveRuntimeSettingsAsync(saved2);
            await vm.RefreshOnActivatedAsync();
            Assert.Equal("ActivatedPrinter", vm.LabelPrinterName);
            Assert.False(vm.IsDirty);
        });

    [Fact]
    public Task Page_AdaptsSideColumnsAtNarrowWidths_AndRendersAllCategoriesAt1024x600()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };

            page.Measure(new Size(1360, 820));
            page.Arrange(new Rect(0, 0, 1360, 820));
            page.UpdateLayout();
            var root = Assert.IsType<Grid>(page.FindName("RootLayout"));
            // 第四轮：德语分类名/概览值更长，宽屏两侧列加宽到 252/276
            Assert.Equal(252, root.ColumnDefinitions[0].Width.Value);
            Assert.Equal(12, root.ColumnDefinitions[1].Width.Value);
            Assert.Equal(276, root.ColumnDefinitions[4].Width.Value);

            // 1024 宽屏窗口扣除边距后约 996：两侧收紧，中间区仍保有可用宽度
            // （德语长词下两侧列比旧版宽 40/36px，中间区仍 > 500px，1024x600 走查图排版正常）
            page.Measure(new Size(996, 560));
            page.Arrange(new Rect(0, 0, 996, 560));
            page.UpdateLayout();
            Assert.Equal(228, root.ColumnDefinitions[0].Width.Value);
            Assert.Equal(8, root.ColumnDefinitions[1].Width.Value);
            Assert.Equal(236, root.ColumnDefinitions[4].Width.Value);
            Assert.True(root.ColumnDefinitions[2].ActualWidth >= 500,
                $"center width was {root.ColumnDefinitions[2].ActualWidth:0.#}");

            // 中等宽度（如 1100）走中间档
            page.Measure(new Size(1100, 700));
            page.Arrange(new Rect(0, 0, 1100, 700));
            page.UpdateLayout();
            Assert.Equal(248, root.ColumnDefinitions[0].Width.Value);
            Assert.Equal(264, root.ColumnDefinitions[4].Width.Value);

            // 1024×600 下 6 个分类都能正常布局且不超出页面宽度
            page.Measure(new Size(996, 560));
            page.Arrange(new Rect(0, 0, 996, 560));
            var panelNames = new[]
            {
                "ModeCategoryPanel", "PortsCategoryPanel", "PowerCategoryPanel",
                "AppearanceCategoryPanel", "PrintingCategoryPanel", "MaintenanceCategoryPanel"
            };
            for (int i = 0; i < panelNames.Length; i++)
            {
                vm.SelectedCategoryIndex = i;
                page.UpdateLayout();
                var panel = Assert.IsType<StackPanel>(page.FindName(panelNames[i]));
                Assert.Equal(Visibility.Visible, panel.Visibility);
                Assert.True(panel.ActualWidth > 0);
                Assert.True(panel.ActualWidth <= 996, $"{panelNames[i]} width {panel.ActualWidth}");
            }
        });

    [Fact]
    public Task PendingHighRiskHint_UpdatesLive_AndThemeAndPolicySummaryFollowState()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            Assert.False(vm.HasPendingHighRiskChanges);

            vm.TestVoltage = 230;
            Assert.True(vm.HasPendingHighRiskChanges);
            Assert.Contains("230", vm.PendingHighRiskText, StringComparison.Ordinal);
            vm.TestVoltage = 220;
            Assert.False(vm.HasPendingHighRiskChanges);

            string production = vm.EnvironmentPolicySummary;
            Assert.Contains("生产", production, StringComparison.Ordinal);

            bool originalDark = App.IsDarkTheme;
            try
            {
                App.ApplyTheme(false, persist: false);
                vm.OnThemeChanged();
                string lightText = vm.ThemeToggleText;
                Assert.NotNull(vm.ThemeToggleIcon);
                Assert.Contains("深色", lightText, StringComparison.Ordinal);

                App.ApplyTheme(true, persist: false);
                vm.OnThemeChanged();
                string darkText = vm.ThemeToggleText;
                Assert.NotEqual(lightText, darkText);
                Assert.Contains("浅色", darkText, StringComparison.Ordinal);
                Assert.NotNull(vm.ThemeToggleIcon);
            }
            finally
            {
                App.ApplyTheme(originalDark, persist: false);
                vm.OnThemeChanged();
            }
        });

    [Fact]
    public Task FocusValidationIssue_SwitchesToOffendingCategory_WithoutThrowing()
        => _ui.RunAsync(async () =>
        {
            var repo = new OnlineTestRepository(_factory);
            var vm = new SystemSettingsViewModel(repo);
            await vm.LoadAsync();
            var page = new SystemSettingsPageView { DataContext = vm };
            var window = new Window
            {
                Content = page,
                Width = 1000,
                Height = 700,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            window.Show();
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                Assert.Equal(0, vm.SelectedCategoryIndex);

                vm.TestVoltage = 0;
                var issue = vm.ValidateAll();
                Assert.NotNull(issue);
                await page.FocusValidationIssueAsync(issue!);
                Assert.Equal(2, vm.SelectedCategoryIndex); // 电压与 IO

                var powerPanel = Assert.IsType<StackPanel>(page.FindName("PowerCategoryPanel"));
                Assert.Equal(Visibility.Visible, powerPanel.Visibility);
            }
            finally
            {
                window.Close();
            }
        });

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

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
