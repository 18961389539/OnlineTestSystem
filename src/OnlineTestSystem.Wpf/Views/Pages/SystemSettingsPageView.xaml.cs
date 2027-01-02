using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using SystemSettingsValidationIssue = OnlineTestSystem.Wpf.ViewModels.SystemSettingsViewModel.SystemSettingsValidationIssue;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class SystemSettingsPageView : UserControl, ISectionFocusHost
{
    public Func<Task>? ToggleThemeRequested { get; set; }
    public Func<Task>? OnSettingsSavedAsync { get; set; }

    private const double CompactWidthThreshold = 1000;
    private const double MediumWidthThreshold = 1180;

    private Window? _hostWindow;

    public SystemSettingsPageView()
    {
        InitializeComponent();
        SizeChanged += OnPageSizeChanged;
        PreviewKeyDown += OnPagePreviewKeyDown;
        Loaded += OnLoadedHookWindowActivation;
        Unloaded += OnUnloadedUnhookWindowActivation;
    }

    /// <summary>
    /// 按页面可用宽度收紧两侧固定列，把空间让给中间表单：
    /// 1366 宽屏保持 216/12/244；1024 窄屏（或 125%/150% 界面缩放）收为 176/8/200，
    /// 配合电压字段换行、报告标签换行与 Logo 整行布局，避免固定列把中间区挤到不可用。
    /// </summary>
    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout(e.NewSize.Width);

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;

        double nav;
        double gap;
        double overview;
        // 德语分类名（Geräte & Schnittstellen）与概览值（Beim Drucken fragen）比中文长约 40%，
        // 宽屏/紧凑两档两侧固定列同步加宽，中间表单仍保有充足宽度（1366 下约 800px）。
        if (width >= MediumWidthThreshold)
        {
            nav = 252;
            gap = 12;
            overview = 276;
        }
        else if (width >= CompactWidthThreshold)
        {
            nav = 248;
            gap = 10;
            overview = 264;
        }
        else if (width >= 860)
        {
            nav = 228;
            gap = 8;
            overview = 236;
        }
        else
        {
            nav = 200;
            gap = 6;
            overview = 208;
        }

        if (Math.Abs(NavColumn.Width.Value - nav) > 0.1) NavColumn.Width = new GridLength(nav);
        if (Math.Abs(NavGapColumn.Width.Value - gap) > 0.1) NavGapColumn.Width = new GridLength(gap);
        if (Math.Abs(OverviewGapColumn.Width.Value - gap) > 0.1) OverviewGapColumn.Width = new GridLength(gap);
        if (Math.Abs(OverviewColumn.Width.Value - overview) > 0.1) OverviewColumn.Width = new GridLength(overview);
    }

    /// <summary>Ctrl+S：仅在页面可见且确有可保存修改时触发保存（与右下角保存按钮同一路径）。</summary>
    private void OnPagePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        if (!IsVisible) return;
        if (DataContext is SystemSettingsViewModel vm && vm.CanSaveSettings)
            AsyncHandler.Run(SaveSystemSettingsAsync, Loc.T("NavSettings", "System settings"));
    }

    /// <summary>窗口重新获得焦点时静默重扫系统串口（USB 转串口插拔后状态不用手动刷新）。</summary>
    private void OnLoadedHookWindowActivation(object sender, RoutedEventArgs e)
    {
        if (_hostWindow != null) return;
        if (Window.GetWindow(this) is not { } window) return;
        _hostWindow = window;
        window.Activated += OnHostWindowActivated;
    }

    private void OnUnloadedUnhookWindowActivation(object sender, RoutedEventArgs e)
    {
        if (_hostWindow == null) return;
        _hostWindow.Activated -= OnHostWindowActivated;
        _hostWindow = null;
    }

    private void OnHostWindowActivated(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        if (DataContext is SystemSettingsViewModel vm) vm.RefreshPortScanSilently();
    }

    /// <summary>
    /// 分区可能位于未选中的类别里（默认都是 Collapsed，直接高亮会静默失败）：
    /// 校验失败定位和配置包「前往修复」都先经过这里切到对应类别。
    /// 0 运行模式 / 1 设备与串口 / 2 电压与 IO / 3 界面与交互 / 4 报告与打印 / 5 配置维护。
    /// </summary>
    public bool PrepareSection(string sectionKey)
    {
        int? category = sectionKey switch
        {
            SectionKeys.SystemMode => 0,
            SectionKeys.SystemPorts => 1,
            SectionKeys.SystemVoltage or SectionKeys.SystemIoMap => 2,
            SectionKeys.SystemAppearance => 3,
            SectionKeys.SystemReport or SectionKeys.SystemPrinter => 4,
            SectionKeys.SystemPackage => 5,
            _ => null
        };
        if (category is not { } index) return false;
        if (DataContext is SystemSettingsViewModel vm) vm.SelectedCategoryIndex = index;
        return true;
    }

    // 处理器写成「同步入口 + AsyncHandler」：async void 里抛出的异常只会落到全局兜底，
    // 操作员看不到是哪个动作失败。这里统一把动作名带进日志与提示。
    private void OnSaveSystemSettingsClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(SaveSystemSettingsAsync, Loc.T("NavSettings", "System settings"));

    private void OnDiscardChangesClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(DiscardChangesAsync, Loc.T("SysBtnDiscard", "Discard Changes"));

    private async Task DiscardChangesAsync()
    {
        if (DataContext is not SystemSettingsViewModel vm) return;
        await vm.DiscardChangesAsync();
        App.ApplyLanguage(vm.SelectedLanguage);
        UiNotifier.Info(Loc.T("MsgSystemSettingsDiscarded", "Unsaved system settings discarded."));
    }

    private async Task SaveSystemSettingsAsync()
    {
        if (DataContext is not SystemSettingsViewModel vm) return;
        // 校验问题优先级高于高风险确认：先让用户把非法输入改对，再确认会影响台架行为的变更。
        if (vm.ValidateAll() == null && !await ConfirmHighRiskChangesAsync())
            return;

        if (await vm.SaveAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnSettingsSavedAsync != null) await OnSettingsSavedAsync();
        }
        else
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            if (vm.LastValidationIssue is { } issue)
                await FocusValidationIssueAsync(issue);
        }
    }

    /// <summary>
    /// 保存前确认高风险差异（全局试验电压、待机自动开测）。
    /// 页面保存与离开/关闭时的保存共用；无差异直接返回 true。
    /// </summary>
    public async Task<bool> ConfirmHighRiskChangesAsync(IReadOnlyList<string>? changes = null)
    {
        if (DataContext is not SystemSettingsViewModel vm) return true;
        changes ??= await vm.GetHighRiskChangesAsync();
        if (changes.Count == 0) return true;

        string detail = string.Join(Environment.NewLine, changes.Select(change => "· " + change));
        var answer = UiNotifier.ShowDialog(
            Window.GetWindow(this),
            Loc.F("MsgHighRiskSettingsConfirm",
                "以下变更会影响台架行为，确认保存吗？\n\n{0}", detail),
            Loc.T("TitleConfirmHighRisk", "确认高风险变更"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }

    /// <summary>把用户送到出错设置项：切类别 → 等布局 → 聚焦/闪烁具体控件，找不到字段时退回分区级闪烁。</summary>
    public async Task FocusValidationIssueAsync(SystemSettingsValidationIssue issue)
    {
        PrepareSection(issue.SectionKey);
        await Dispatcher.Yield(DispatcherPriority.Loaded);

        if (TryResolveFieldElement(issue) is { } target)
        {
            target.BringIntoView();
            if (target is TextBox box)
            {
                box.Focus();
                box.SelectAll();
            }
            else
            {
                target.Focus();
            }
            SectionHighlighter.Flash(target);
            return;
        }
        SectionHighlighter.Focus(issue.SectionKey);
    }

    private FrameworkElement? TryResolveFieldElement(SystemSettingsValidationIssue issue)
    {
        if (string.IsNullOrEmpty(issue.Field)) return null;
        return FindBoundElement(this, issue.Field);
    }

    private static FrameworkElement? FindBoundElement(DependencyObject root, string path)
    {
        foreach (var element in VisualDescendants(root).OfType<FrameworkElement>())
        {
            if (element is TextBox text && HasBinding(text, TextBox.TextProperty, path))
                return text;
            if (element is ComboBox combo
                && (HasBinding(combo, Selector.SelectedValueProperty, path)
                    || HasBinding(combo, Selector.SelectedItemProperty, path)
                    || HasBinding(combo, ComboBox.TextProperty, path)))
                return combo;
        }
        return null;
    }

    private static bool HasBinding(DependencyObject element, DependencyProperty property, string path)
        => BindingOperations.GetBinding(element, property)?.Path?.Path == path;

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

    /// <summary>有未保存修改时禁止导入/导出，避免导入后静默覆盖未保存修改、导出到数据库旧值。</summary>
    private bool EnsureConfigPackageEditable()
    {
        if (DataContext is SystemSettingsViewModel { IsDirty: true })
        {
            UiNotifier.Info(Loc.T("MsgConfigPackageBlockedDirty",
                "Save or discard unsaved changes before importing or exporting a configuration package."));
            return false;
        }
        return true;
    }

    /// <summary>配置包导出：整包（机型 + 标定 + 运行 + 标签），不含测试记录与班次产量。</summary>
    private void OnExportConfigClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ExportConfigAsync, Loc.T("BtnExportConfig", "Export configuration"));

    private async Task ExportConfigAsync()
    {
        if (!EnsureConfigPackageEditable()) return;
        var dialog = new SaveFileDialog
        {
            Filter = ConfigPackageConstants.FileFilter,
            DefaultExt = ConfigPackageConstants.FileExtension,
            FileName = $"Config_{DateTime.Now:yyyyMMdd_HHmm}{ConfigPackageConstants.FileExtension}",
            InitialDirectory = Directory.Exists(App.ExportDirectory) ? App.ExportDirectory : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var service = GetServices().GetRequiredService<ConfigPackageService>();
            await service.ExportAsync(dialog.FileName, ReportTextsProvider.SoftwareVersion);
            UiNotifier.Success(Loc.F("MsgConfigExported", "Configuration exported: {0}", Path.GetFileName(dialog.FileName)));

            var logger = GetServices().GetService<AuditLogger>();
            if (logger != null)
                await logger.LogAsync(AuditActions.ExportConfigPackage, Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigExportFailed", "Export failed: {0}", ConfigErrorText.Describe(ex)),
                Loc.T("TitleExportError", "Export Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    /// <summary>配置包导入：先校验 → 预览变更 → 勾选范围 → 自动备份 → 按名合并。</summary>
    private void OnImportConfigClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ImportConfigAsync, Loc.T("BtnImportConfig", "Import configuration"));

    private async Task ImportConfigAsync()
    {
        if (!EnsureConfigPackageEditable()) return;
        var dialog = new OpenFileDialog
        {
            Filter = ConfigPackageConstants.FileFilter,
            DefaultExt = ConfigPackageConstants.FileExtension,
            InitialDirectory = Directory.Exists(App.ExportDirectory) ? App.ExportDirectory : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var package = await ConfigPackageService.ReadAsync(dialog.FileName);
            var issues = ConfigPackageService.Validate(package);
            if (issues.Count > 0)
            {
                string detail = string.Join(Environment.NewLine,
                    issues.Take(12).Select(ConfigPackageText.DescribeIssue));
                UiNotifier.ShowDialog(
                    Window.GetWindow(this),
                    Loc.F("MsgConfigInvalid", "Configuration package is invalid:\n{0}", detail),
                    Loc.T("TitleValidation", "Validation"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            string version = ReportTextsProvider.SoftwareVersion;
            var service = GetServices().GetRequiredService<ConfigPackageService>();
            var preview = await service.PreviewAsync(package, version);

            var window = new ConfigPackageWindow(preview) { Owner = Window.GetWindow(this) };
            if (window.ShowDialog() != true) return;

            string backupDir = Path.Combine(
                string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
                "ConfigBackup");
            var result = await service.ImportAsync(package, window.SelectedScope, backupDir, version);

            var logger = GetServices().GetService<AuditLogger>();
            if (logger != null)
            {
                await logger.LogAsync(AuditActions.ImportConfigPackage, Path.GetFileName(dialog.FileName),
                    after: new
                    {
                        window.SelectedScope,
                        result.ModelsAdded,
                        result.ModelsUpdated,
                        result.CalibrationsSaved,
                        result.BackupPath
                    });
            }

            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigImported",
                    "Import finished.\nModels added: {0}\nModels updated: {1}\nCalibrations: {2}\n\nPrevious configuration backed up to:\n{3}",
                    result.ModelsAdded, result.ModelsUpdated, result.CalibrationsSaved, result.BackupPath),
                Loc.T("TitleNotice", "Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            if (OnSettingsSavedAsync != null)
                await OnSettingsSavedAsync();
            else if (DataContext is SystemSettingsViewModel vm)
                await vm.LoadAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigImportFailed", "Import failed: {0}", ConfigErrorText.Describe(ex)),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static IServiceProvider GetServices()
        => (Application.Current as App)?.Services
           ?? throw new InvalidOperationException("Application services are not available.");

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ToggleThemeAsync, Loc.T("BtnToggleTheme", "Switch theme"));

    private async Task ToggleThemeAsync()
    {
        if (ToggleThemeRequested != null) await ToggleThemeRequested();
    }
    /// <summary>报告 Logo 选择：路径变化后由 VM 即时校验并生成缩略图；生成 PDF 时才会再次读取原图。</summary>
    private void OnBrowseReportLogoClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SystemSettingsViewModel vm) return;
        var dialog = new OpenFileDialog
        {
            Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
            vm.ReportLogoPath = dialog.FileName;
    }

    private void OnTestPrintLabelClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(PreviewTestLabelAsync, Loc.T("BtnTestPrintLabel", "Print test label"));

    /// <summary>
    /// 测试标签：读取当前生产机种的标签尺寸与当前选中的打印机生成样张预览；
    /// 不写库、不产生测试记录，只用于验证打印机与标签纸设置。
    /// </summary>
    private async Task PreviewTestLabelAsync()
    {
        if (DataContext is not SystemSettingsViewModel vm) return;

        var printer = GetServices().GetService<LabelPrintService>() ?? new LabelPrintService();
        double widthMm = 60;
        double heightMm = 40;
        string modelName = "PREVIEW";
        try
        {
            var model = await GetServices().GetRequiredService<OnlineTestRepository>().GetActiveModelAsync();
            if (!string.IsNullOrWhiteSpace(model.ModelName)) modelName = model.ModelName;
            widthMm = model.LabelWidthMm;
            heightMm = model.LabelHeightMm;
        }
        catch
        {
            // 没有可用机种（或配置未就绪）时退回 60×40 常用尺寸，仍可验证打印机连通。
        }

        var record = new TestRecord
        {
            RecId = "PREVIEW",
            Sn = "PREVIEW-SN",
            ModelName = modelName,
            TestValue = "OK",
            AddTime = DateTime.Now
        };
        var options = LabelOptions.From(vm.LabelPrinterName, widthMm, heightMm);
        var document = printer.BuildDocument(record, options);
        new LabelPreviewWindow(document, printer, options)
        {
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        }.ShowDialog();
    }

    /// <summary>语言下拉选中即预览切换，不必先找到顶部"保存"。</summary>
    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (DataContext is not SystemSettingsViewModel vm) return;
        if (string.IsNullOrWhiteSpace(vm.SelectedLanguage)) return;
        App.ApplyLanguage(vm.SelectedLanguage);
    }
}
