using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Pages;
using Serilog;

namespace OnlineTestSystem.Wpf.Views;

public partial class MainWindow : Window
{
    /// <summary>侧边栏展开宽度；收起时为 0，把横向空间全部让给工作区。</summary>
    private const double SidebarExpandedWidth = 82;
    private const string SidebarPreferenceKey = "nav.collapsed";

    public static readonly DependencyProperty IsSidebarCollapsedProperty = DependencyProperty.Register(
        nameof(IsSidebarCollapsed), typeof(bool), typeof(MainWindow),
        new PropertyMetadata(false, (d, _) => ((MainWindow)d).ApplySidebarState()));

    /// <summary>左侧导航栏是否收起为 0 宽；由标题栏按钮切换，并记入界面偏好。</summary>
    public bool IsSidebarCollapsed
    {
        get => (bool)GetValue(IsSidebarCollapsedProperty);
        private set => SetValue(IsSidebarCollapsedProperty, value);
    }

    private readonly MainViewModel _vm;
    private readonly IViewFactory _views;
    private readonly AuditLogger? _audit;
    private readonly ApplicationLifetimeService? _lifetime;
    private bool _hasLoaded;
    private bool _placementRestored;
    private bool _sidebarPreferenceActive;
    private WindowState _lastObservedWindowState;
    private bool _allowClose;
    private bool _isSavingBeforeClose;
    private bool _monitoringPausedByNav;
    private bool _navResumeBlockedBySafety;
    private bool _switchingPage;
    private readonly DispatcherTimer _navBusyTimer;
    private WorkbenchPage _navBusyTarget;

    private HistoryQueryViewModel? _historyVm;
    private ModelSettingsViewModel? _modelSettingsVm;
    private SystemSettingsViewModel? _systemSettingsVm;
    private CalibrationViewModel? _calibVm;
    private DeviceDebugViewModel? _debugVm;
    private DeviceOpsViewModel? _opsVm;
    private DatabaseMaintenanceViewModel? _databaseMaintenanceVm;
    private QualityStatsViewModel? _qualityVm;

    // 功能页控件按首次导航实例化：冷启动只构建首屏测试台，其余 8 个页面首次切入时再构造。
    private HistoryPageView? _historyPage;
    private ModelSettingsPageView? _modelSettingsPage;
    private CalibrationPageView? _calibrationPage;
    private DeviceDebugPageView? _deviceDebugPage;
    private SystemSettingsPageView? _systemSettingsPage;
    private DeviceOpsPageView? _deviceOpsPage;
    private DatabaseMaintenancePageView? _databaseMaintenancePage;
    private QualityStatsPageView? _qualityPage;

    /// <summary>
    /// 取得（必要时创建）功能页控件并挂到对应 Host。Host 的 Visibility 已绑定 IsXxxPage，
    /// 页面自身只负责内容；首次进入某页时才构造，避免启动时一次性解析/构建全部页面。
    /// </summary>
    private static T EnsurePage<T>(Grid host, ref T? page) where T : UserControl, new()
    {
        if (page == null)
        {
            page = new T();
            host.Children.Add(page);
        }
        return page;
    }

    /// <summary>
    /// 兼容重载：老调用方（以及现有测试）传容器即可，内部包装成 <see cref="IViewFactory"/>。
    /// 新代码应当直接传工厂，这样 MainWindow 不再依赖 <see cref="IServiceProvider"/>。
    /// </summary>
    public MainWindow(MainViewModel vm, IServiceProvider services)
        : this(vm, new ServiceProviderViewFactory(services))
    {
    }

    public MainWindow(MainViewModel vm, IViewFactory views)
    {
        _vm = vm;
        _views = views;
        _audit = views.Audit;
        _lifetime = views.Lifetime;
        InitializeComponent();
        DataContext = vm;
        InitializeMeasurementLayout();
        _lastObservedWindowState = WindowState;

        // 切页慢于 160ms 才显示等待遮罩：快速切页不闪，慢切页（首次构页/暂停监控/重连硬件）有明确反馈。
        _navBusyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(160)
        };
        _navBusyTimer.Tick += (_, _) =>
        {
            _navBusyTimer.Stop();
            if (_switchingPage) ShowNavigationBusy(_navBusyTarget);
        };

        PreviewTextInput += OnPreviewTextInput;
        PreviewKeyDown += OnPreviewKeyDown;

        vm.RequestBarcodeHandler = () =>
            Dispatcher.InvokeAsync(() =>
            {
                var dlg = new BarcodeInputWindow { Owner = this };
                return dlg.ShowDialog() == true ? dlg.BarcodeValue : null;
            }).Task;

        vm.ConfirmResetHandler = () =>
            Dispatcher.InvokeAsync(() =>
            {
                var confirm = UiNotifier.ShowDialog(
                    this,
                    Loc.T("MsgResetStatsBody", "Reset shift statistics (Total / OK / NG / Pass Rate)? This cannot be undone."),
                    Loc.T("MsgResetStatsTitle", "Confirm Reset"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                return confirm == MessageBoxResult.Yes;
            }).Task;

        // 旧版电压处理口径：启动时实测与设定偏差达到 VolDiffer 弹窗确认；上电 <1V 可重试一次。
        vm.ConfirmVoltageMismatchHandler = diff =>
            Dispatcher.InvokeAsync(() =>
            {
                var confirm = UiNotifier.ShowDialog(
                    this,
                    Loc.F("MsgVoltageMismatchConfirm",
                        "实际电压和设定电压相差 {0:0.#} V，是否继续测试？", diff),
                    Loc.T("TitleAlarm", "Alarm"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);
                return confirm == MessageBoxResult.Yes;
            }).Task;

        vm.ConfirmPowerOnRetryHandler = () =>
            Dispatcher.InvokeAsync(() =>
            {
                var confirm = UiNotifier.ShowDialog(
                    this,
                    Loc.T("MsgPowerOnFailedVoltage",
                        "电源上电失败，请检查交直流档位是否正确。确认后单击“是”重试，单击“否”停止测试。"),
                    Loc.T("TitleAlarm", "Alarm"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);
                return confirm == MessageBoxResult.Yes;
            }).Task;

        // 旧版手动测试模式：每轮测试开始前弹一次 frmElecInput 等效输入框，
        // 只保存功率因数（旧版写 ConditionSet.ini [POWER] POWERFACTOR；这里存本机 UI 偏好）。
        vm.RequestManualElectricInputHandler = () =>
            Dispatcher.InvokeAsync<ManualElectricInput?>(() =>
            {
                double initialPowerFactor = 1.0;
                string? saved = App.LoadUiPreference("manual.pf");
                if (double.TryParse(saved, NumberStyles.Float, CultureInfo.InvariantCulture, out double savedPf)
                    && double.IsFinite(savedPf) && savedPf >= 0)
                {
                    initialPowerFactor = savedPf;
                }

                var dlg = new ManualElectricInputWindow(initialPowerFactor) { Owner = this };
                if (dlg.ShowDialog() != true) return null;

                App.SaveUiPreference(
                    "manual.pf",
                    dlg.Input.PowerFactor.ToString("0.####", CultureInfo.InvariantCulture));
                return dlg.Input;
            }).Task;

        Loaded += (_, _) =>
        {
            _hasLoaded = true;
            // 隐藏的测试窗口（ShowInTaskbar=false / 透明）不参与本机窗口偏好。
            if (ShowInTaskbar && Opacity > 0.5)
            {
                RestoreWindowPlacement();
                RestoreSidebarPreference();
            }
            UpdateMaximizeVisual();
            UpdateDisplayVisibility();
            if (!App.LoadHasSeenOnboarding())
                _vm.IsOnboardingVisible = true;
            FocusBarcodeInput();
        };
        Activated += (_, _) => FocusBarcodeInput();
        IsVisibleChanged += (_, _) => UpdateDisplayVisibility();
        Closing += OnWindowClosing;

        // 切换语言后，把各 VM 里用 C# 拼接的文案也刷一遍，避免中英混排。
        App.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => App.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(string language)
    {
        try
        {
            _vm.RefreshLocalizedText(language);
            _modelSettingsVm?.RefreshLocalizedText();
            _systemSettingsVm?.RefreshLocalizedText();
            _historyVm?.RefreshLocalizedText();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Refresh localized text failed");
        }
    }

    // ── 最大化时贴齐显示器工作区（rcWork），不盖任务栏 ─────────────────────
    // WindowStyle=None + WindowChrome 下，系统默认把最大化窗口铺到整块显示器（rcMonitor），
    // 任务栏会压住页面最底部。这里用 WM_GETMINMAXINFO 把最大位置/尺寸钳到 rcWork：
    // 最大化按钮、双击标题栏、Win+Up、首次启动都只占工作区；也不再把 Topmost 设为 true
    // 去和任务栏争抢层级（任务栏仍可能浮在窗口之上，且会挡住系统对话框）。
    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;
    private const int SPI_SETWORKAREA = 0x002F;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT Reserved;
        public POINT MaxSize;
        public POINT MaxPosition;
        public POINT MinTrackSize;
        public POINT MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public MaximizedWorkArea.RECT rcMonitor;
        public MaximizedWorkArea.RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out MaximizedWorkArea.RECT lpRect);

    private bool _workAreaClampPending;
    private bool _normalClampPending;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            if (TryGetMonitorInfo(hwnd, out var info))
            {
                var bounds = MaximizedWorkArea.Compute(info.rcMonitor, info.rcWork);

                // MaxPosition 是相对显示器左上角的偏移量：工作区可能因任务栏在左/上而不从 (0,0) 开始
                mmi.MaxPosition.X = bounds.MaxPositionX;
                mmi.MaxPosition.Y = bounds.MaxPositionY;
                mmi.MaxSize.X = bounds.MaxSizeX;
                mmi.MaxSize.Y = bounds.MaxSizeY;
                mmi.MaxTrackSize.X = bounds.MaxSizeX;
                mmi.MaxTrackSize.Y = bounds.MaxSizeY;

                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
            }
            return IntPtr.Zero;
        }

        // 任务栏移动/自动隐藏、分辨率或 DPI 变化后，Windows 不会重新询问所有最大化窗口的边界；
        // 这里只调度一次延迟校正，等当前消息与 WPF 自身的处理完成后再把窗口对齐到新工作区。
        if (msg == WM_DISPLAYCHANGE
            || msg == WM_DPICHANGED
            || (msg == WM_SETTINGCHANGE && wParam.ToInt64() == SPI_SETWORKAREA))
        {
            ScheduleWorkAreaClamp();
        }

        return IntPtr.Zero;
    }

    private void ScheduleWorkAreaClamp()
    {
        if (_workAreaClampPending) return;
        _workAreaClampPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _workAreaClampPending = false;
            ClampMaximizedWindowToWorkArea();
        }));
    }

    /// <summary>最大化窗口在任务栏/分辨率/DPI 变化后重新贴齐当前显示器工作区。</summary>
    private void ClampMaximizedWindowToWorkArea()
    {
        if (!IsVisible || WindowState != WindowState.Maximized) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !TryGetMonitorInfo(hwnd, out var info)) return;

        SetWindowPos(hwnd, IntPtr.Zero,
            info.rcWork.Left, info.rcWork.Top,
            info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private static bool TryGetMonitorInfo(IntPtr hwnd, out MONITORINFO info)
    {
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
    }

    private void OnSidebarToggleClick(object sender, RoutedEventArgs e)
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;

        // 只读界面偏好仅在真实可见窗口生效，离屏测试/隐藏窗口不读写本机配置。
        if (!_sidebarPreferenceActive) return;
        try
        {
            App.SaveUiPreference(SidebarPreferenceKey, IsSidebarCollapsed ? "1" : "0");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Save sidebar preference failed");
        }
    }

    /// <summary>把收起状态落到布局：导航列 0/82，窄栏整块隐藏避免残留边线。</summary>
    private void ApplySidebarState()
    {
        if (NavColumn == null || NavRail == null) return;
        bool collapsed = IsSidebarCollapsed;
        NavColumn.Width = new GridLength(collapsed ? 0 : SidebarExpandedWidth);
        NavRail.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>沿用窗口位置偏好同一时机（真实窗口 Loaded）恢复侧边栏状态。</summary>
    private void RestoreSidebarPreference()
    {
        _sidebarPreferenceActive = true;
        try
        {
            IsSidebarCollapsed = string.Equals(
                App.LoadUiPreference(SidebarPreferenceKey), "1", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Restore sidebar preference failed");
        }
    }

    private void OnAppearanceButtonClick(object sender, RoutedEventArgs e)
    {
        AppearancePopup.IsOpen = true;
    }

    private void OnAppearanceOptionClick(object sender, RoutedEventArgs e)
    {
        AppearancePopup.IsOpen = false;
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        AppearancePopup.IsOpen = false;
        AsyncHandler.Run(RequestThemeChangeAsync, Loc.T("BtnToggleTheme", "Switch theme"));
    }

    private void OnUiScaleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }
            || !double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale))
            return;

        App.ApplyUiScale(scale);
        AppearancePopup.IsOpen = false;
    }

    private void OnHelpButtonClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = true;
    }

    private void OnOpenCurrentPageManualClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = false;
        HelpWindow.ShowOrActivate(this, _vm.CurrentPage);
    }

    private void OnOpenShortcutsClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = false;
        ShowShortcutsDialog();
    }

    private void OnShowOnboardingClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = false;
        _vm.IsOnboardingVisible = true;
        if (_vm.CurrentPage != WorkbenchPage.TestBench && _vm.CanSwitchPage)
            Navigate(WorkbenchPage.TestBench);
    }

    private void OnDismissOnboardingClick(object sender, RoutedEventArgs e)
    {
        _vm.IsOnboardingVisible = false;
        App.SaveHasSeenOnboarding(true);
    }

    private void OnTroubleshootHardwareClick(object sender, RoutedEventArgs e)
    {
        HelpWindow.ShowOrActivate(this, HelpWindow.TroubleshootingPageIndex);
    }

    private void ShowShortcutsDialog()
    {
        UiNotifier.ShowDialog(
            this,
            ShortcutCatalog.BuildCheatSheetText(),
            Loc.T("ShortcutsDialogTitle", "Shortcuts & Tips"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    /// <summary>
    /// 主测试台全局扫码捕获：焦点不在文本输入控件时，把扫码枪字符重定向到条码框，
    /// 避免扫码内容落入按钮或丢失；空格留给键盘导航，不拦截。
    /// </summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_vm.IsTestBenchPage || !_vm.UseBarcode || string.IsNullOrEmpty(e.Text) || e.Text == " ") return;
        if (e.Text.Any(char.IsControl) || IsTextInputFocused()) return;
        if (Keyboard.FocusedElement is not DependencyObject focused || Window.GetWindow(focused) != this) return;

        if (_vm.IsTesting) return;
        bool shouldReplace = _vm.IsBarcodeConfirmed
            || (TxtSn.Text.Length > 0 && TxtSn.SelectionLength == TxtSn.Text.Length);
        TxtSn.Focus();
        if (shouldReplace)
        {
            TxtSn.Text = e.Text;
            TxtSn.CaretIndex = TxtSn.Text.Length;
        }
        else
        {
            TxtSn.AppendText(e.Text);
            TxtSn.CaretIndex = TxtSn.Text.Length;
        }
        e.Handled = true;
    }

    private void OnClearBarcodeClick(object sender, RoutedEventArgs e)
    {
        _vm.ClearBarcodeCommand.Execute(null);
        TxtSn.Focus();
    }

    private void OnBarcodePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.IsTesting) return;
        if (!ShortcutCatalog.TryMatch(ShortcutScope.TestBench, e, out var shortcut)) return;

        switch (shortcut.Id)
        {
            case ShortcutIds.BarcodeClear:
                _vm.ClearBarcodeCommand.Execute(null);
                e.Handled = true;
                break;
            case ShortcutIds.BarcodeConfirm:
                if (!_vm.ConfirmBarcodeInput()) return;
                TxtSn.SelectAll();
                e.Handled = true;
                break;
        }
    }

    private void OnReprintLastLabelClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ReprintLastLabelAsync, Loc.T("BtnReprintLabel", "Reprint label"));

    private async Task ReprintLastLabelAsync()
    {
        if (!_vm.CanPrintLastLabel || _vm.LastTestRecord is not { } record) return;

        var printer = _views.LabelPrinter;
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        double width = snapshot?.LabelWidthMm is > 0 ? snapshot.LabelWidthMm : _vm.ActiveModel.LabelWidthMm;
        double height = snapshot?.LabelHeightMm is > 0 ? snapshot.LabelHeightMm : _vm.ActiveModel.LabelHeightMm;
        var options = LabelOptions.From(_vm.RuntimeSettings.LabelPrinterName, width, height);
        var document = printer.BuildDocument(record, options);

        new LabelPreviewWindow(document, printer, options) { Owner = this }.ShowDialog();

        if (_audit != null)
            await _audit.LogAsync(AuditActions.PrintLabel, record.RecId,
                detail: $"{record.Sn} · {record.ModelName} · {record.TestValue}");
    }

    private void OnViewLastDetailClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanViewLastDetail || _vm.LastTestRecord is not { } record) return;

        var repo = _views.Repository;
        var builder = _views.ReportBuilder;
        var detailVm = new HistoryDetailViewModel(repo, builder);
        new RecordDetailWindow(detailVm, record) { Owner = this }.ShowDialog();
    }

    /// <summary>
    /// 调试页离开/切主题/退出前的输出安全提示：任一 IO 输出通道（含 DC/AC 供电继电器）或程控电源仍开启都需要拦截，
    /// 并逐项列出处于 ON 的输出，避免只提示「气缸」而漏掉供电继电器。
    /// </summary>
    private bool TryGetDebugOutputWarning(out string title, out string body)
    {
        title = string.Empty;
        body = string.Empty;
        if (_debugVm == null) return false;

        var activeOutputs = _debugVm.GetActiveOutputLabels();
        if (activeOutputs.Count == 0) return false;

        title = Loc.T("MsgDebugOutputsActiveTitle", "Debug outputs are still ON");
        body = Loc.F(
            "MsgDebugOutputsActiveBody",
            "The following outputs are still ON:\n{0}\n\nThe app will try to turn them off and disconnect before leaving. Make sure the bench is safe first.",
            string.Join("\n", activeOutputs.Select(output => "  · " + output)));
        return true;
    }

    private static bool IsTextInputFocused()
    {
        DependencyObject? element = Keyboard.FocusedElement as DependencyObject;
        while (element != null)
        {
            if (element is TextBoxBase or PasswordBox) return true;
            element = element is Visual
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutCatalog.TryMatch(ShortcutScope.Global, e, out var shortcut)
            || (_vm.CurrentPage == WorkbenchPage.Quality
                && ShortcutCatalog.TryMatch(ShortcutScope.Quality, e, out shortcut)))
        {
            HandleShortcut(shortcut, e);
            return;
        }

        // 主测试台：F9 请求启动（程控供电模式下产品开测前不带电，无法靠电流触发）
        if (_vm.CurrentPage == WorkbenchPage.TestBench
            && !IsTextInputFocused()
            && ShortcutCatalog.TryMatch(ShortcutScope.TestBench, e, out var benchShortcut)
            && benchShortcut.Id == ShortcutIds.StartTest)
        {
            _vm.RequestStart();
            e.Handled = true;
        }
    }

    /// <summary>
    /// 全局与质量页快捷键的动作分派。手势只在 <see cref="ShortcutCatalog"/> 声明，
    /// 这里只负责「按 Id 做动作」，不再比对 Key。
    /// </summary>
    private void HandleShortcut(ShortcutDefinition shortcut, KeyEventArgs e)
    {
        switch (shortcut.Id)
        {
            case ShortcutIds.Help:
                HelpWindow.ShowOrActivate(this, _vm.CurrentPage);
                break;
            case ShortcutIds.CheatSheet:
                ShowShortcutsDialog();
                break;
            case ShortcutIds.SwitchPage:
                Navigate((WorkbenchPage)((int)ShortcutCatalog.Normalize(e.Key) - (int)Key.D1));
                break;
            case ShortcutIds.QualityTabs:
                if (_qualityVm == null) return;
                _qualityVm.SelectedTabIndex = (int)ShortcutCatalog.Normalize(e.Key) - (int)Key.D1;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>
    /// 即时切换浅色/深色主题：不动正在运行的数据、硬件与未保存表单，也不需要重启进程。
    /// </summary>
    private Task RequestThemeChangeAsync()
    {
        _vm.ToggleThemeCommand.Execute(null);
        return Task.CompletedTask;
    }

    private async Task SwitchPageAsync(WorkbenchPage target)
    {
        if (_vm.CurrentPage == target) return;
        if (!_vm.CanSwitchPage && target != WorkbenchPage.TestBench) return;

        _switchingPage = true;
        _navBusyTarget = target;
        _navBusyTimer.Stop();
        _navBusyTimer.Start();
        try
        {
            await SwitchPageCoreAsync(target);
        }
        finally
        {
            _navBusyTimer.Stop();
            HideNavigationBusy();
            _switchingPage = false;
        }
    }

    /// <summary>切页较慢时显示等待遮罩（触摸屏唯一的过程反馈），内容带目标页面名称。</summary>
    internal void ShowNavigationBusy(WorkbenchPage target)
    {
        NavBusyTitle.Text = Loc.F("MsgNavigatingTo", "正在进入：{0}", NavigationPageName(target));
        NavBusyDetail.Text = Loc.T("MsgNavigatingHint", "正在准备页面与设备，请稍候…");
        NavBusyOverlay.Visibility = Visibility.Visible;
    }

    internal void HideNavigationBusy()
    {
        if (NavBusyOverlay.Visibility != Visibility.Collapsed)
            NavBusyOverlay.Visibility = Visibility.Collapsed;
    }

    private static string NavigationPageName(WorkbenchPage page) => page switch
    {
        WorkbenchPage.TestBench => Loc.T("NavTestBench", "在线测试"),
        WorkbenchPage.History => Loc.T("NavHistory", "历史记录"),
        WorkbenchPage.ModelSettings => Loc.T("NavModels", "机种配方"),
        WorkbenchPage.Calibration => Loc.T("NavCalibration", "校准"),
        WorkbenchPage.DeviceDebug => Loc.T("NavDeviceDebug", "调试"),
        WorkbenchPage.SystemSettings => Loc.T("NavSystemShort", "系统设置"),
        WorkbenchPage.DeviceOps => Loc.T("NavDeviceOps", "设备运维"),
        WorkbenchPage.DatabaseMaintenance => Loc.T("NavDatabaseMaintenance", "数据库维护"),
        WorkbenchPage.Quality => Loc.T("NavQuality", "质量统计"),
        _ => string.Empty
    };

    /// <summary>
    /// 导航的唯一出口：同步挡并发 + 异常兜底。
    /// <para>
    /// 切页里有多个 await（未保存确认、停机、加载页面数据），快速连点会让两条切换交叉执行，
    /// 互相踩 <c>_monitoringPausedByNav</c> / <c>_navResumeBlockedBySafety</c>——
    /// 一条刚恢复监控、另一条又把它暂停。所以切换期间的第二次点击直接丢弃。
    /// </para>
    /// <para>
    /// 上报用 <see cref="AsyncHandler"/>：失败时能说出"切换页面"这个动作，
    /// 而不是全局兜底那句没有上下文的 "Unhandled UI exception"。
    /// </para>
    /// </summary>
    private void Navigate(WorkbenchPage target)
    {
        if (_switchingPage) return;
        AsyncHandler.Run(() => SwitchPageAsync(target), Loc.T("ActNavigate", "Switching page"));
    }

    /// <summary>
    /// 顶部告警条上的「前往修复」：切到出错的页面，把目标分区滚到可见并双闪 2 秒。
    /// </summary>
    private void OnGoFixClick(object sender, RoutedEventArgs e)
    {
        if (_vm.ConfigFixTarget is not { } target) return;

        if (_switchingPage) return;
        AsyncHandler.Run(() => GoToSectionAsync(target), Loc.T("ActGoToField", "Go to the setting"));
    }

    private async Task GoToSectionAsync(ConfigErrorTarget target)
    {
        await SwitchPageAsync(target.Page);

        // 用户放弃"未保存改动"确认时页面没切走，此时高亮另一页的分区没有意义。
        if (_vm.CurrentPage != target.Page) return;

        // 系统设置要先切到对应类别，否则分区还是 Collapsed（不可见 → 不闪）。
        CurrentSectionHost()?.PrepareSection(target.SectionKey);

        // 切类别只是改了 Visibility，布局要到下一次 Loaded 优先级才完成。
        await Dispatcher.Yield(DispatcherPriority.Loaded);

        if (!SectionHighlighter.Focus(target.SectionKey))
            Log.Debug("Section {SectionKey} is not visible after navigation; skipped highlight", target.SectionKey);
    }

    /// <summary>当前页是否需要在定位前做前置动作（切类别）——目前只有系统设置需要。</summary>
    private ISectionFocusHost? CurrentSectionHost() => _vm.CurrentPage switch
    {
        WorkbenchPage.ModelSettings => _modelSettingsPage as ISectionFocusHost,
        WorkbenchPage.Calibration => _calibrationPage as ISectionFocusHost,
        WorkbenchPage.SystemSettings => _systemSettingsPage as ISectionFocusHost,
        WorkbenchPage.TestBench => null,
        _ => null
    };

    private async Task SwitchPageCoreAsync(WorkbenchPage target)
    {
        // 离开校准页前保护未保存的标定修改：与切换箱型的口径一致，确认后才丢弃。
        if (_vm.CurrentPage == WorkbenchPage.Calibration
            && target != WorkbenchPage.Calibration
            && !ConfirmLeaveCalibrationWithUnsavedChanges())
            return;

        if (_vm.CurrentPage == WorkbenchPage.DeviceOps)
            _opsVm?.PausePolling();

        if (_vm.CurrentPage == WorkbenchPage.DeviceDebug && _debugVm != null)
        {
            if (TryGetDebugOutputWarning(out var debugTitle, out var debugBody))
            {
                var leave = UiNotifier.ShowDialog(
                    this,
                    debugBody,
                    debugTitle,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (leave != MessageBoxResult.Yes) return;
            }
            // 清理会同时关闭全部 IO 输出通道与两台程控电源并回读确认；未确认关闭的项目必须明确告知现场。
            var cleanupFailures = await _debugVm.CleanupAsync();
            if (cleanupFailures.Count > 0)
            {
                UiNotifier.Warning(Loc.F(
                    "MsgDebugCleanupFailed",
                    "Some debug outputs could not be confirmed OFF: {0}. Check the bench before continuing.",
                    string.Join("; ", cleanupFailures)));
            }
        }

        if ((_vm.CurrentPage == WorkbenchPage.ModelSettings && _modelSettingsVm is { IsDirty: true })
            || (_vm.CurrentPage == WorkbenchPage.SystemSettings && _systemSettingsVm is { IsDirty: true }))
        {
            if (!await ConfirmSaveDirtySettingsAsync()) return;
        }

        // 配方页只改数据库，不碰串口/IO，不需要为了切机种而停机；
        // 只有会接管硬件的校准页、设备调试页和系统设置页才要求独占停机。
        bool targetNeedsHardwareExclusive =
            target is WorkbenchPage.Calibration or WorkbenchPage.DeviceDebug or WorkbenchPage.SystemSettings;
        if (targetNeedsHardwareExclusive && !_monitoringPausedByNav)
        {
            try
            {
                await _vm.PauseMonitoringAsync();
            }
            catch (HardwareSafetyException ex)
            {
                // 输出状态无法确认时不再弹「是否仍进入该页面」：监控本来就会保持暂停并断开硬件，
                // 这个确认框只会打断操作。这里只记录日志并标记「恢复监控需确认」，
                // 离开页面时仍会提示检查测试台后再恢复监控。
                Log.Warning(ex, "Outputs could not be confirmed OFF when switching to {Page}; monitoring stays paused", target);
                _navResumeBlockedBySafety = true;
            }
            _monitoringPausedByNav = true;
        }

        switch (target)
        {
            case WorkbenchPage.History:
                _historyVm ??= _views.History;
                EnsurePage(HistoryHost, ref _historyPage).DataContext = _historyVm;
                break;

            case WorkbenchPage.ModelSettings:
                await EnsureModelSettingsLoadedAsync();
                var modelSettingsPage = EnsurePage(ModelSettingsHost, ref _modelSettingsPage);
                modelSettingsPage.DataContext = _modelSettingsVm;
                // 走降级路径：配方被拒时只弹顶部告警条 + 暂停生产，不把异常抛进 async void 处理器
                modelSettingsPage.OnModelSettingsCommittedAsync = () => _vm.TryReloadConfigurationAsync();
                break;

            case WorkbenchPage.SystemSettings:
                bool systemSettingsAlreadyLoaded = _systemSettingsVm != null;
                await EnsureSystemSettingsLoadedAsync();
                var systemSettingsPage = EnsurePage(SystemSettingsHost, ref _systemSettingsPage);
                systemSettingsPage.DataContext = _systemSettingsVm;
                systemSettingsPage.ToggleThemeRequested = RequestThemeChangeAsync;
                systemSettingsPage.OnSettingsSavedAsync = async () =>
                {
                    await _vm.TryReloadConfigurationAsync();
                    if (_modelSettingsVm != null) await _modelSettingsVm.LoadAsync();
                    if (_systemSettingsVm != null)
                    {
                        await _systemSettingsVm.LoadAsync();
                        App.ApplyLanguage(_systemSettingsVm.SelectedLanguage);
                    }
                };
                // 再次进入页面时重新读取（无未保存修改）并重扫串口，避免看到别处改配置/插拔串口后的旧状态。
                if (systemSettingsAlreadyLoaded && _systemSettingsVm != null)
                    await _systemSettingsVm.RefreshOnActivatedAsync();
                break;

            case WorkbenchPage.Calibration:
                _calibVm ??= _views.Calibration;
                EnsurePage(CalibrationHost, ref _calibrationPage).BindViewModel(_calibVm);
                double.TryParse(_vm.RtVoltage, out double liveV);
                await _calibVm.LoadAsync(liveV, _vm.RuntimeSettings.TestVoltage, TestBoxes.ResolveBox(_vm.ActiveModel));
                // 试算预览用"最近一次全开步骤的原始读数"；没测过就传 null，界面会说明原因
                _calibVm.SetRawSample(_vm.LastRawSample);
                break;

            case WorkbenchPage.DeviceDebug:
                _debugVm ??= _views.DeviceDebug;
                EnsurePage(DeviceDebugHost, ref _deviceDebugPage).BindViewModel(_debugVm);
                await _debugVm.InitializeAsync();
                break;

            case WorkbenchPage.DeviceOps:
                // 运维页不暂停监控：它本身就在看设备健康
                _opsVm ??= _views.DeviceOps;
                EnsurePage(DeviceOpsHost, ref _deviceOpsPage).Bind(_opsVm);
                await _opsVm.ActivateAsync();
                break;

            case WorkbenchPage.DatabaseMaintenance:
                // 维护中心只读库/文件，不接管硬件；测试中由各命令自行拒绝执行。
                _databaseMaintenanceVm ??= _views.DatabaseMaintenance;
                EnsurePage(DatabaseMaintenanceHost, ref _databaseMaintenancePage).Bind(_databaseMaintenanceVm);
                await _databaseMaintenanceVm.ActivateAsync();
                break;

            case WorkbenchPage.Quality:
                // 质量统计只读库，不占硬件，也不需要暂停监控
                _qualityVm ??= _views.QualityStats;
                _qualityVm.DrilldownRequested = OpenQualityDrilldownAsync;
                EnsurePage(QualityHost, ref _qualityPage).Bind(_qualityVm);
                await _qualityVm.ActivateAsync();
                break;
        }

        _vm.CurrentPage = target;
        _ = Dispatcher.BeginInvoke(new Action(() => FadeInPage(target)), DispatcherPriority.Render);

        if (!targetNeedsHardwareExclusive && _monitoringPausedByNav)
        {
            _monitoringPausedByNav = false;
            if (_navResumeBlockedBySafety)
            {
                var resume = UiNotifier.ShowDialog(
                    this,
                    Loc.T("MsgResumeUnsafeOutputs",
                        "Outputs were not confirmed OFF when monitoring was paused. Check the bench and power it on only when it is safe. Resume monitoring now?"),
                    Loc.T("TitleHardwareSafety", "Hardware Safety"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;
                if (!resume)
                {
                    // 尚未确认安全：继续保持停机，绝不自动恢复监控。
                    _monitoringPausedByNav = true;
                    return;
                }
                _navResumeBlockedBySafety = false;
            }
            await _vm.ResumeMonitoringAsync();
        }

        if (target == WorkbenchPage.TestBench)
            FocusBarcodeInput();
    }

    private async Task OpenQualityDrilldownAsync(QualityDrilldownRequest request)
    {
        try
        {
            await SwitchPageAsync(WorkbenchPage.History);
            if (_historyVm != null)
                await _historyVm.ApplyQualityDrilldownAsync(request);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Open quality drilldown failed");
            UiNotifier.Error(Loc.F("MsgQualityDrilldownFailed", "Failed to open history records: {0}", ex.Message));
        }
    }

    private void FocusBarcodeInput()
    {
        if (!_vm.IsTestBenchPage || !_vm.UseBarcode || _vm.IsTesting
            || !TxtSn.IsVisible)
            return;
        TxtSn.Focus();
    }

    private void FadeInPage(WorkbenchPage page)
    {
        FrameworkElement? host = page switch
        {
            WorkbenchPage.TestBench => TestBenchHost,
            WorkbenchPage.History => HistoryHost,
            WorkbenchPage.ModelSettings => ModelSettingsHost,
            WorkbenchPage.Calibration => CalibrationHost,
            WorkbenchPage.DeviceDebug => DeviceDebugHost,
            WorkbenchPage.SystemSettings => SystemSettingsHost,
            WorkbenchPage.DeviceOps => DeviceOpsHost,
            WorkbenchPage.DatabaseMaintenance => DatabaseMaintenanceHost,
            WorkbenchPage.Quality => QualityHost,
            _ => null
        };

        if (host == null) return;

        host.BeginAnimation(OpacityProperty, null);
        host.Opacity = 0;
        host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private async Task EnsureModelSettingsLoadedAsync()
    {
        if (_modelSettingsVm == null)
        {
            _modelSettingsVm = _views.ModelSettings;
            await _modelSettingsVm.LoadAsync();
        }
    }

    private async Task EnsureSystemSettingsLoadedAsync()
    {
        if (_systemSettingsVm == null)
        {
            _systemSettingsVm = _views.SystemSettings;
            await _systemSettingsVm.LoadAsync();
        }
    }

    /// <summary>
    /// 当前在校准页且有未保存标定修改时，切页/关闭前询问是否丢弃。
    /// 只在当前页就是校准页时询问，避免在其他页反复被已经“确认丢弃”的残留表单拦住。
    /// </summary>
    private bool ConfirmLeaveCalibrationWithUnsavedChanges()
    {
        if (_vm.CurrentPage != WorkbenchPage.Calibration) return true;
        if (_calibVm is not { HasUnsavedChanges: true }) return true;
        return UiNotifier.ShowDialog(
            this,
            Loc.T("MsgCalibLeaveUnsaved",
                "The calibration page has unsaved changes. Leaving will discard them. Continue?"),
            Loc.T("NavCalibration", "Calibration"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async Task<bool> ConfirmSaveDirtySettingsAsync()
    {
        bool isModelPage = _vm.CurrentPage == WorkbenchPage.ModelSettings
                           && _modelSettingsVm is { IsDirty: true };
        bool isSystemPage = _vm.CurrentPage == WorkbenchPage.SystemSettings
                            && _systemSettingsVm is { IsDirty: true };
        if (!isModelPage && !isSystemPage) return true;

        var choice = UiNotifier.ShowDialog(
            this,
            Loc.T("MsgSaveSettingsOnClose", "Save modified settings before leaving? (Requires admin login; click 'No' to discard changes.)"),
            Loc.T("TitleSaveSettings", "Save Settings"),
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return false;
        if (choice == MessageBoxResult.No)
        {
            if (isModelPage && _modelSettingsVm != null)
                await _modelSettingsVm.DiscardChangesAsync();
            if (isSystemPage && _systemSettingsVm != null)
            {
                await _systemSettingsVm.DiscardChangesAsync();
                App.ApplyLanguage(_systemSettingsVm.SelectedLanguage);
            }
            return true;
        }

        if (isModelPage)
        {
            if (_modelSettingsVm == null) return false;
            var modelSettingsPage = EnsurePage(ModelSettingsHost, ref _modelSettingsPage);
            if (!modelSettingsPage.EnsureInputsValidForSave(out var message))
            {
                UiNotifier.ShowDialog(this, message, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (!_modelSettingsVm.ValidateModelFields(out var modelError))
            {
                UiNotifier.ShowDialog(this, modelError, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            bool allowOverwrite = _modelSettingsVm.WillOverwriteAnotherRecipe;
            if (allowOverwrite)
            {
                var overwrite = UiNotifier.ShowDialog(
                    this,
                    Loc.F(
                        "MsgConfirmOverwriteModel",
                        "Recipe '{0}' already exists. Overwrite all of its parameters with the current form?",
                        _modelSettingsVm.ModelName.Trim()),
                    Loc.T("TitleOverwriteRecipe", "Overwrite Recipe"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (overwrite != MessageBoxResult.Yes) return false;
            }
            if (!await _modelSettingsVm.SaveModelAsync(allowOverwrite)) return false;

            await OfferActivateAfterSaveAsync();
        }
        else
        {
            if (_systemSettingsVm == null) return false;
            // 与编辑页保存走同一个全量校验入口：IO 冲突、电压非法、串口问题都要弹窗并定位到出错设置项，
            // 不能校验失败后静默中止（表现为点了"是"既不保存也不离开/关闭）。
            var issue = _systemSettingsVm.ValidateAll();
            if (issue != null)
            {
                _systemSettingsVm.ShowValidationNotice(issue.Message);
                UiNotifier.ShowDialog(this, issue.Message, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
                if (_systemSettingsPage != null)
                    await _systemSettingsPage.FocusValidationIssueAsync(issue);
                else
                    await GoToSectionAsync(new ConfigErrorTarget(WorkbenchPage.SystemSettings, issue.SectionKey, issue.Field));
                return false;
            }

            var highRiskChanges = await _systemSettingsVm.GetHighRiskChangesAsync();
            if (highRiskChanges.Count > 0)
            {
                bool confirmed;
                if (_systemSettingsPage != null)
                {
                    confirmed = await _systemSettingsPage.ConfirmHighRiskChangesAsync(highRiskChanges);
                }
                else
                {
                    string detail = string.Join(Environment.NewLine, highRiskChanges.Select(change => "· " + change));
                    confirmed = UiNotifier.ShowDialog(
                        this,
                        Loc.F("MsgHighRiskSettingsConfirm", "以下变更会影响台架行为，确认保存吗？\n\n{0}", detail),
                        Loc.T("TitleConfirmHighRisk", "确认高风险变更"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No) == MessageBoxResult.Yes;
                }
                if (!confirmed) return false;
            }

            if (!await _systemSettingsVm.SaveAsync())
            {
                // 校验问题已在上面拦截；这里失败通常是写库异常，同样必须让用户看到原因，不能静默中止。
                UiNotifier.ShowDialog(
                    this,
                    _systemSettingsVm.StatusNotice,
                    Loc.T("TitleSaveError", "Save Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }
        }

        if (!await _vm.TryReloadConfigurationAsync()) return false;
        UiNotifier.Success(isModelPage
            ? Loc.T("MsgRecipeSettingsSaved", "Recipe settings saved.")
            : Loc.T("MsgSystemSettingsSaved", "System settings saved."));
        return true;
    }

    /// <summary>
    /// 保存完一个"不是当前生产机种"的配方后，顺手问一句要不要切过去。
    /// 不问的话，用户还得回列表找到那一行再点"选用"——新建机种的收尾动作从来没结束过。
    /// </summary>
    private async Task OfferActivateAfterSaveAsync()
    {
        if (_modelSettingsVm is null) return;
        if (_modelSettingsVm.IsSelectedModelActive) return; // 已经是生产机种，没有可问的

        var answer = UiNotifier.ShowDialog(
            this,
            Loc.F("MsgConfirmActivateAfterSave",
                "Recipe '{0}' was saved. Activate it as the production model now? If not, the test bench keeps the current model.",
                _modelSettingsVm.ModelName.Trim()),
            Loc.T("TitleActivateAfterSave", "Activate model"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        if (!await _modelSettingsVm.ActivateSelectedModelAsync())
        {
            // 选用失败的原因（权限 / 仍脏 / 主台正在测试）已由 VM 自己的提示说过，这里不再重复弹窗。
            Log.Information("Activate after save was declined or failed; staying on the previous model");
        }
    }

    /// <summary>
    /// 进入培训演练。必须先把风险说清楚再让人点：
    /// Mock 只伪造读数，上电/断电/气缸都是真实动作，台架上不能有产品。
    /// </summary>
    private void OnStartTrainingClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanStartTraining) return;

        var confirm = UiNotifier.ShowDialog(
            this,
            Loc.T("MsgTrainingStartConfirm",
                "Start a training session?\n\n· Hardware switches to mock readings; power on/off and cylinders are still REAL.\n· Results are not stored and labels are not printed.\n· Make sure the test bench is EMPTY before you start."),
            Loc.T("TitleTrainingSession", "Training session"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        AsyncHandler.Run(async () =>
        {
            if (await _vm.EnterTrainingAsync())
                UiNotifier.Info(Loc.T("MsgTrainingStarted", "Training session started. Results will not be stored."));
            else
                UiNotifier.Warning(Loc.T("MsgTrainingNotStarted", "Training session could not be started (a test is running or permission is missing)."));
        }, Loc.T("ActStartTraining", "Starting training session"));
    }

    private void OnExitTrainingClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanExitTraining) return;
        AsyncHandler.Run(async () =>
        {
            await _vm.ExitTrainingAsync();
            UiNotifier.Success(Loc.T("MsgTrainingStopped", "Training session ended. Hardware restored to the saved configuration."));
        }, Loc.T("ActEndTraining", "Ending training session"));
    }

    private void OnDismissIncompleteTestsClick(object sender, RoutedEventArgs e)
        => _vm.HasIncompleteTests = false;

    private void OnNavTestBenchClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.TestBench);
    private void OnNavHistoryClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.History);
    private void OnNavModelSettingsClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.ModelSettings);
    private void OnNavCalibrationClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.Calibration);
    private void OnNavDeviceDebugClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.DeviceDebug);
    private void OnNavSystemSettingsClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.SystemSettings);
    private void OnNavDeviceOpsClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.DeviceOps);
    private void OnNavDatabaseMaintenanceClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.DatabaseMaintenance);
    private void OnNavQualityClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.Quality);

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        WindowState previous = _lastObservedWindowState;
        _lastObservedWindowState = WindowState;
        UpdateMaximizeVisual();
        UpdateDisplayVisibility();

        // 从最大化/最小化还原成普通窗口时，WPF 的 RestoreBounds 可能仍按整屏居中或旧坐标，
        // 底部伸到任务栏后面；等本次状态切换与布局完成后把窗口挪回当前显示器工作区。
        if (WindowState == WindowState.Normal && previous != WindowState.Normal)
            ScheduleNormalWorkAreaClamp();
    }

    private void ScheduleNormalWorkAreaClamp()
    {
        if (_normalClampPending) return;
        _normalClampPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _normalClampPending = false;
            ClampNormalWindowToWorkArea();
        }));
    }

    /// <summary>普通（还原）窗口超出当前显示器工作区时，把它收缩/平移到工作区内。</summary>
    private void ClampNormalWindowToWorkArea()
    {
        if (!IsVisible || WindowState != WindowState.Normal) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !TryGetMonitorInfo(hwnd, out var info)) return;
        if (!GetWindowRect(hwnd, out var current)) return;

        var target = MaximizedWorkArea.ClampIntoWorkArea(current, info.rcWork);
        if (target.Left == current.Left && target.Top == current.Top
            && target.Right == current.Right && target.Bottom == current.Bottom)
            return;

        SetWindowPos(hwnd, IntPtr.Zero, target.Left, target.Top,
            target.Right - target.Left, target.Bottom - target.Top,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>窗口最小化或被隐藏时暂停测试台实时数据显示（监控与安全判定仍按安全周期运行）。</summary>
    private void UpdateDisplayVisibility()
        => _vm.SetWindowDisplayVisible(_hasLoaded && IsVisible && WindowState != WindowState.Minimized);

    private void UpdateMaximizeVisual()
    {
        bool isMaximized = WindowState == WindowState.Maximized;

        // 最大化只贴齐显示器工作区（不压任务栏，也不把 Topmost 设为 true 与任务栏/系统对话框抢层级）。
        RootContainer.Margin = isMaximized
            ? new Thickness(7)
            : new Thickness(0);

        if (TryFindResource(isMaximized ? "Icon.Restore" : "Icon.Maximize") is Geometry geo)
            MaxRestoreIcon.Data = geo;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        SaveWindowPlacement();
        if (!_hasLoaded || _allowClose) return;

        // 关闭链路里有 await（未保存确认、停硬件、保存流水号）。async void 处理器一旦 yield，
        // WPF 就已经按当时的 e.Cancel 决定关不关了——窗口会在停机动作还没跑完时先消失。
        // 所以这里同步取消本次关闭；真正关闭统一由 ConfirmAndCloseAsync 末尾的
        // _allowClose = true + Close() 完成，任何"用户反悔"的分支只要 return 就行。
        e.Cancel = true;
        if (_isSavingBeforeClose) return;
        _isSavingBeforeClose = true;
        AsyncHandler.Run(ConfirmAndCloseAsync, Loc.T("ActCloseApp", "Exiting application"));
    }

    /// <summary>本机固定工位：首次最大化启动，之后记住窗口状态与上次尺寸位置。</summary>
    private void RestoreWindowPlacement()
    {
        if (_placementRestored) return;
        _placementRestored = true;

        try
        {
            string? json = App.LoadUiPreference("window.placement");
            if (string.IsNullOrWhiteSpace(json))
            {
                WindowState = WindowState.Maximized;
                return;
            }

            var saved = JsonSerializer.Deserialize<WindowPlacement>(json);
            if (saved == null) return;
            if (saved.State == WindowState.Maximized)
            {
                WindowState = WindowState.Maximized;
                return;
            }

            var work = SystemParameters.WorkArea;
            double width = Math.Clamp(saved.Width, MinWidth, Math.Max(MinWidth, work.Width));
            double height = Math.Clamp(saved.Height, MinHeight, Math.Max(MinHeight, work.Height));
            Left = Math.Clamp(saved.Left, work.Left, Math.Max(work.Left, work.Right - width));
            Top = Math.Clamp(saved.Top, work.Top, Math.Max(work.Top, work.Bottom - height));
            Width = width;
            Height = height;
            WindowState = WindowState.Normal;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Restore window placement failed");
        }
    }

    private void SaveWindowPlacement()
    {
        if (!_placementRestored) return;

        try
        {
            var bounds = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            var placement = new WindowPlacement(WindowState, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            App.SaveUiPreference("window.placement", JsonSerializer.Serialize(placement));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Save window placement failed");
        }
    }

    private sealed record WindowPlacement(WindowState State, double Left, double Top, double Width, double Height);

    private async Task ConfirmAndCloseAsync()
    {
        try
        {
            await ConfirmAndCloseCoreAsync();
        }
        finally
        {
            // 只有真正关掉（_allowClose）才保持置位，其余路径都允许重新发起关闭。
            if (!_allowClose) _isSavingBeforeClose = false;
        }
    }

    private async Task ConfirmAndCloseCoreAsync()
    {
        if (_vm.IsTesting)
        {
            var confirm = UiNotifier.ShowDialog(
                this,
                Loc.T("MsgConfirmExit", "A test is currently in progress. Stop and exit?"),
                Loc.T("TitleConfirmExit", "Confirm Exit"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
        }

        if (_vm.CurrentPage == WorkbenchPage.DeviceDebug && _debugVm != null)
        {
            if (TryGetDebugOutputWarning(out var debugTitle, out var debugBody))
            {
                var confirmLeave = UiNotifier.ShowDialog(
                    this,
                    debugBody,
                    debugTitle,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (confirmLeave != MessageBoxResult.Yes) return;
            }
            var cleanupFailures = await _debugVm.CleanupAsync();
            if (cleanupFailures.Count > 0)
            {
                var forceExit = UiNotifier.ShowDialog(
                    this,
                    Loc.F(
                        "MsgDebugCleanupFailedConfirmExit",
                        "Some debug outputs could not be confirmed OFF:\n{0}\n\nKeep the bench powered off and check the hardware. Close the application anyway?",
                        string.Join("\n", cleanupFailures.Select(failure => "  · " + failure))),
                    Loc.T("TitleConfirmExit", "Confirm Exit"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (forceExit != MessageBoxResult.Yes) return;
            }
        }

        if (!ConfirmLeaveCalibrationWithUnsavedChanges()) return;
        if (!await ConfirmSaveDirtySettingsAsync()) return;

        try
        {
            if (_debugVm != null) await _debugVm.CleanupAsync();
            if (_lifetime != null)
                await _lifetime.PrepareForExitAsync();
            else
                await _vm.SaveSerialNumberAsync();
        }
        catch (OnlineTestSystem.Core.Services.HardwareSafetyException ex)
        {
            Log.Error(ex, "Hardware safety state could not be confirmed before closing");
            var forceExit = UiNotifier.ShowDialog(
                this,
                Loc.F(
                    "MsgForceExitUnsafeOutputs",
                    "Outputs could not be confirmed OFF:\n{0}\n\nKeep the test bench powered off. Close the application anyway?",
                    ConfigErrorText.Describe(ex)),
                Loc.T("TitleConfirmExit", "Confirm Exit"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (forceExit != MessageBoxResult.Yes) return;
        }
        catch (Exception ex)
        {
            if (_lifetime != null)
            {
                try { await _lifetime.ResumeAsync(); }
                catch (Exception resumeEx) { Log.Error(resumeEx, "Failed to resume runtime after close was cancelled"); }
            }
            Log.Error(ex, "Failed to stop application services before closing");
            UiNotifier.ShowDialog(
                this,
                Loc.F(
                    "MsgSaveSnFailed",
                    "Failed to stop safely and save the current work. The application will remain open.\n{0}",
                    ConfigErrorText.Describe(ex)),
                Loc.T("TitleSaveError", "Save Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _allowClose = true;
        App.LanguageChanged -= OnLanguageChanged;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            try { Close(); }
            catch (InvalidOperationException) { }
        }), DispatcherPriority.Background);
    }
}
