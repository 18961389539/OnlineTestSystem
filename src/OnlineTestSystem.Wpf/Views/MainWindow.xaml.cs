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
using Serilog;

namespace OnlineTestSystem.Wpf.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly IViewFactory _views;
    private readonly SessionService _session;
    private readonly LoginPreferencesService? _preferences;
    private readonly AuditLogger? _audit;
    private readonly ApplicationLifetimeService? _lifetime;

    /// <summary>
    /// 容器里注册了 <see cref="SessionService"/> 才启用登录/权限门禁。
    /// 缺省（设计器、预览、单元测试自建的空容器）时退化为「不鉴权、不写审计」，
    /// 避免构造期抛异常，也避免测试里弹模态登录框。
    /// </summary>
    private readonly bool _authEnabled;
    private readonly DispatcherTimer _idleTimer;
    private bool _hasLoaded;
    private bool _placementRestored;
    private bool _allowClose;
    private bool _isSavingBeforeClose;
    private bool _monitoringPausedByNav;
    private bool _navResumeBlockedBySafety;
    private bool _switchingPage;

    private HistoryQueryViewModel? _historyVm;
    private ModelSettingsViewModel? _modelSettingsVm;
    private SystemSettingsViewModel? _systemSettingsVm;
    private CalibrationViewModel? _calibVm;
    private DeviceDebugViewModel? _debugVm;
    private DeviceOpsViewModel? _opsVm;
    private DatabaseMaintenanceViewModel? _databaseMaintenanceVm;
    private QualityStatsViewModel? _qualityVm;
    private UsersAuditViewModel? _usersVm;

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

        // 只解析一次：AuthEnabled 也要看它是否注册，两次取值不能得出不同结论
        var session = views.Session;
        _session = session ?? new SessionService();
        _authEnabled = session != null;
        _audit = views.Audit;
        _lifetime = views.Lifetime;
        _preferences = views.Preferences;
        InitializeComponent();
        DataContext = vm;

        // 空闲超时：每 30 秒检查一次，超时后锁定会话（敏感操作需重新登录）
        _idleTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _idleTimer.Tick += (_, _) => CheckSessionTimeout();
        if (_authEnabled) _idleTimer.Start();
        PreviewMouseDown += (_, _) => _session.Touch();
        PreviewKeyDown += (_, _) => _session.Touch();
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
                if (confirm != MessageBoxResult.Yes) return false;
                return EnsurePermission(AppPermission.ResetStatistics);
            }).Task;

        Loaded += (_, _) =>
        {
            _hasLoaded = true;
            // 隐藏的测试窗口（ShowInTaskbar=false / 透明）不参与本机窗口偏好。
            if (ShowInTaskbar && Opacity > 0.5) RestoreWindowPlacement();
            UpdateMaximizeVisual();
            UpdateDisplayVisibility();
            if (_preferences != null && !_preferences.LoadHasSeenOnboarding())
                _vm.IsOnboardingVisible = true;
            FocusBarcodeInput();
        };
        Activated += (_, _) => FocusBarcodeInput();
        IsVisibleChanged += (_, _) => UpdateDisplayVisibility();
        Closing += OnWindowClosing;

        // 切换语言后，把各 VM 里用 C# 拼接的文案也刷一遍，避免中英混排。
        App.LanguageChanged += OnLanguageChanged;
        if (_authEnabled) _session.Changed += OnSessionChanged;
        Closed += (_, _) =>
        {
            App.LanguageChanged -= OnLanguageChanged;
            if (_authEnabled) _session.Changed -= OnSessionChanged;
        };

    }

    private void OnSessionChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(OnSessionChanged);
            return;
        }

        if (_modelSettingsVm != null)
        {
            bool roleCanEditModels = !_authEnabled || RolePermissions.Has(_session.Role, AppPermission.EditModels);
            _modelSettingsVm.CanEditModels = roleCanEditModels;
            if (!roleCanEditModels && _modelSettingsVm.IsDirty)
                _ = _modelSettingsVm.DiscardChangesAsync();
        }

        if (!_vm.CanAccessPage(_vm.CurrentPage) && !_vm.IsTesting)
        {
            if (_vm.CurrentPage == WorkbenchPage.SystemSettings && _systemSettingsVm is { IsDirty: true })
            {
                _ = _systemSettingsVm.DiscardChangesAsync();
                App.ApplyLanguage(_systemSettingsVm.SelectedLanguage);
            }
            Navigate(WorkbenchPage.TestBench);
        }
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

    // ── 最大化时铺满整块显示器（真全屏，覆盖任务栏）──────────────────────
    // WindowStyle=None + WindowChrome 下，用 WM_GETMINMAXINFO 把最大尺寸/位置
    // 钳到 rcMonitor（整屏）而不是 rcWork（工作区），配合最大化时 Topmost=true
    // 压住任务栏，底部流程步骤条与页面内容铺满全屏。
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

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
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfo(monitor, ref info))
        {
            var screen = info.rcMonitor;

            // MaxPosition 是相对显示器左上角的偏移量；全屏从显示器 (0,0) 开始
            mmi.MaxPosition.X = 0;
            mmi.MaxPosition.Y = 0;

            int width = Math.Max(320, screen.Right - screen.Left);
            int height = Math.Max(240, screen.Bottom - screen.Top);
            mmi.MaxSize.X = width;
            mmi.MaxSize.Y = height;
            mmi.MaxTrackSize.X = width;
            mmi.MaxTrackSize.Y = height;

            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void CheckSessionTimeout()
    {
        if (!_authEnabled || !_session.IsExpired) return;

        _session.Lock();
        _ = _audit?.LogAsync(AuditActions.SessionTimeout, _session.UserName,
            detail: $"idle over {_session.TimeoutMinutes} min");
        UiNotifier.Info(Loc.T("AuthSessionLocked", "Session locked after inactivity. Sign in again for privileged actions."));
    }

    /// <summary>权限门禁：当前会话有权限直接放行，否则弹出登录框，登录后复核一次。</summary>
    private bool EnsurePermission(AppPermission permission)
    {
        if (!_authEnabled || _session.Has(permission))
        {
            _session.Touch();
            return true;
        }

        var accounts = _views.Accounts;
        if (accounts == null) return false;
        var login = new LoginWindow(accounts, _session) { Owner = this };
        login.ShowDialog();
        _session.Touch();

        if (_session.Has(permission)) return true;

        UiNotifier.Warning(Loc.T("AuthPermissionDenied", "The signed-in account is not allowed to do this."));
        return false;
    }

    private bool EnsureAdminUnlocked() => EnsurePermission(AppPermission.EditSystemSettings);

    private void OnAdminToggleClick(object sender, RoutedEventArgs e)
    {
        if (!_authEnabled) return;

        // 用户胶囊：切换账号 / 解锁会话
        var accounts = _views.Accounts;
        if (accounts == null) return;
        var login = new LoginWindow(accounts, _session) { Owner = this };
        if (login.ShowDialog() == true && login.IsAuthenticated)
        {
            _session.Touch();
            UiNotifier.Success(Loc.F("AuthSignedInAs", "Signed in as {0} ({1}).",
                _session.DisplayName, _session.RoleName));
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
        AsyncHandler.Run(RequestThemeChangeAsync, Loc.T("MsgThemeRestartTitle", "Switch Theme"));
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
        HelpWindow.ShowOrActivate(this, (int)_vm.CurrentPage, _vm.CurrentRole);
    }

    private void OnOpenRoleCardClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = false;
        HelpWindow.ShowOrActivate(this, HelpWindow.GetRoleDocPageIndex(_vm.CurrentRole), _vm.CurrentRole);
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
        _preferences?.SaveHasSeenOnboarding(true);
    }

    private void OnExportRoleCardPdfClick(object sender, RoutedEventArgs e)
    {
        HelpPopup.IsOpen = false;
        HelpWindow.ExportRoleQuickCardPdf(this, _vm.CurrentRole);
    }

    private void OnTroubleshootHardwareClick(object sender, RoutedEventArgs e)
    {
        HelpWindow.ShowOrActivate(this, HelpWindow.TroubleshootingPageIndex, _vm.CurrentRole);
    }

    private void OnQuickSwitchModelClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(async () =>
        {
            if (!_vm.CanSwitchPage) return;
            await _vm.LoadQuickSwitchModelsAsync();
            QuickModelPopup.IsOpen = true;
        }, Loc.T("QuickSwitchModelTitle", "Quick-switch model"));

    private void OnQuickModelItemClick(object sender, RoutedEventArgs e)
    {
        QuickModelPopup.IsOpen = false;
        if (sender is not Button { Tag: VacuumModelSetting model }) return;
        AsyncHandler.Run(() => QuickActivateModelAsync(model), Loc.T("ActActivateRecipe", "Activating recipe"));
    }

    private async Task QuickActivateModelAsync(VacuumModelSetting model)
    {
        if (!_vm.CanSwitchPage) return;
        if (string.Equals(_vm.ActiveModel.ModelName, model.ModelName, StringComparison.OrdinalIgnoreCase))
            return;
        if (!EnsurePermission(AppPermission.RunTest)) return;

        var confirm = UiNotifier.ShowDialog(
            this,
            Loc.F(
                "MsgConfirmActivateModel",
                "Activate recipe '{0}' for production? New tests will use this recipe.",
                model.ModelName),
            Loc.T("TitleConfirm", "Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        if (await _vm.QuickActivateModelAsync(model))
        {
            if (_modelSettingsVm is { IsDirty: false })
                await _modelSettingsVm.LoadAsync();
            UiNotifier.Success(Loc.F("MsgModelSelected", "Selected active model: {0}", model.ModelName));
        }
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
        if (!EnsurePermission(AppPermission.PrintReport)) return;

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
        if (!EnsurePermission(AppPermission.ViewHistory)) return;

        var repo = _views.Repository;
        var builder = _views.ReportBuilder;
        var detailVm = new HistoryDetailViewModel(repo, builder);
        new RecordDetailWindow(detailVm, record) { Owner = this }.ShowDialog();
    }

    /// <summary>
    /// 调试页离开/切主题/退出前的输出安全提示：气缸或程控电源任一仍开启都需要拦截。
    /// </summary>
    private bool TryGetDebugOutputWarning(out string title, out string body)
    {
        title = string.Empty;
        body = string.Empty;
        if (_debugVm == null) return false;

        bool cylinderOn = _debugVm.IsCylinderChannelOn();
        bool supplyOn = _debugVm.IsSupplyOutputOn;
        if (!cylinderOn && !supplyOn) return false;

        if (supplyOn && !cylinderOn)
        {
            title = Loc.T("MsgDebugSupplyExitTitle", "Supply output still on");
            body = Loc.T("MsgDebugSupplyExitBody",
                "Programmable supply output is still ON. Turn it off before leaving.");
            return true;
        }

        title = Loc.T("MsgDebugExitTitle", "Cylinder still on");
        body = Loc.T("MsgDebugExitBody",
            "Cylinder channel is still ON. Make sure the bench is safe before leaving.");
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
                HelpWindow.ShowOrActivate(this, (int)_vm.CurrentPage, _vm.CurrentRole);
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
    /// 主题切换会重启进程：必须先检查测试状态、调试气缸与未保存修改，避免绕过窗口关闭流程。
    /// </summary>
    private async Task RequestThemeChangeAsync()
    {
        if (_vm.IsTesting)
        {
            UiNotifier.Warning(Loc.T("MsgThemeBlockedTesting", "测试进行中，无法切换主题。请等待当前测试结束后再试。"));
            return;
        }

        if (_vm.CurrentPage == WorkbenchPage.CalibrationDebug
            && TryGetDebugOutputWarning(out _, out var debugWarningBody))
        {
            UiNotifier.ShowDialog(
                this,
                debugWarningBody,
                Loc.T("MsgThemeRestartTitle", "切换主题"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!await ConfirmSaveDirtySettingsAsync()) return;

        var confirm = UiNotifier.ShowDialog(
            this,
            Loc.T("MsgThemeRestartBody", "切换主题需要重启应用才能完整生效。是否立即重启？"),
            Loc.T("MsgThemeRestartTitle", "切换主题"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            if (_debugVm != null) await _debugVm.CleanupAsync();
            await _vm.SaveSerialNumberAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to prepare for theme restart");
            UiNotifier.ShowDialog(
                this,
                Loc.F("MsgSaveSnFailed", "保存流水号失败，程序将保持运行。\n{0}", ex.Message),
                Loc.T("TitleSaveError", "保存错误"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _vm.ToggleThemeCommand.Execute(null);
    }

    private async Task SwitchPageAsync(WorkbenchPage target)
    {
        if (_vm.CurrentPage == target) return;
        if (!_vm.CanSwitchPage && target != WorkbenchPage.TestBench) return;
        if (!_vm.CanAccessPage(target)) return;

        _switchingPage = true;
        try
        {
            await SwitchPageCoreAsync(target);
        }
        finally
        {
            _switchingPage = false;
        }
    }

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

        // 没权限就不要"跳过去但什么也改不了"：那比不跳更让人以为修好了。
        if (!_vm.CanAccessPage(target.Page))
        {
            UiNotifier.Info(Loc.T(
                "MsgGoFixNoPermission",
                "You do not have permission to change this setting. Ask an administrator to fix it."));
            return;
        }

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
        WorkbenchPage.ModelSettings => ModelSettingsPage as ISectionFocusHost,
        WorkbenchPage.CalibrationDebug => CalibrationDebugPage as ISectionFocusHost,
        WorkbenchPage.SystemSettings => SystemSettingsPage as ISectionFocusHost,
        WorkbenchPage.TestBench => null,
        _ => null
    };

    private async Task SwitchPageCoreAsync(WorkbenchPage target)
    {
        if (_vm.CurrentPage == WorkbenchPage.DeviceOps)
            _opsVm?.PausePolling();

        if (_vm.CurrentPage == WorkbenchPage.CalibrationDebug && _debugVm != null)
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
            await _debugVm.CleanupAsync();
        }

        if ((_vm.CurrentPage == WorkbenchPage.ModelSettings && _modelSettingsVm is { IsDirty: true })
            || (_vm.CurrentPage == WorkbenchPage.SystemSettings && _systemSettingsVm is { IsDirty: true }))
        {
            if (!await ConfirmSaveDirtySettingsAsync()) return;
        }

        // 配方页只改数据库，不碰串口/IO，不需要为了切机种而停机；
        // 只有会接管硬件的标定调试页和系统设置页才要求独占停机。
        bool targetNeedsHardwareExclusive = target is WorkbenchPage.CalibrationDebug or WorkbenchPage.SystemSettings;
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
                HistoryPage.DataContext = _historyVm;
                break;

            case WorkbenchPage.ModelSettings:
                await EnsureModelSettingsLoadedAsync();
                ModelSettingsPage.DataContext = _modelSettingsVm;
                ModelSettingsPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.EditModels);
                ModelSettingsPage.EnsureActivationUnlocked = () => EnsurePermission(AppPermission.RunTest);
                // 走降级路径：配方被拒时只弹顶部告警条 + 暂停生产，不把异常抛进 async void 处理器
                ModelSettingsPage.OnModelSettingsCommittedAsync = () => _vm.TryReloadConfigurationAsync();
                break;

            case WorkbenchPage.SystemSettings:
                await EnsureSystemSettingsLoadedAsync();
                SystemSettingsPage.DataContext = _systemSettingsVm;
                SystemSettingsPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.EditSystemSettings);
                SystemSettingsPage.ToggleThemeRequested = RequestThemeChangeAsync;
                SystemSettingsPage.ChangePasswordRequested = () =>
                {
                    if (!_authEnabled) return;
                    if (!_session.IsAuthenticated)
                    {
                        EnsurePermission(AppPermission.RunTest);
                        return;
                    }
                    var accounts = _views.Accounts;
                    if (accounts == null || _session.CurrentUser == null) return;
                    new ChangePasswordWindow(accounts, _session.CurrentUser.Id) { Owner = this }.ShowDialog();
                };
                SystemSettingsPage.OnSettingsSavedAsync = async () =>
                {
                    await _vm.TryReloadConfigurationAsync();
                    if (_modelSettingsVm != null) await _modelSettingsVm.LoadAsync();
                    if (_systemSettingsVm != null)
                    {
                        await _systemSettingsVm.LoadAsync();
                        App.ApplyLanguage(_systemSettingsVm.SelectedLanguage);
                    }
                };
                break;

            case WorkbenchPage.CalibrationDebug:
                _calibVm ??= _views.Calibration;
                _debugVm ??= _views.DeviceDebug;
                CalibrationDebugPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.EditCalibration);
                CalibrationDebugPage.BindViewModels(_calibVm, _debugVm);
                double.TryParse(_vm.RtVoltage, out double liveV);
                await _calibVm.LoadAsync(liveV, _vm.ActiveModel.RotateVol);
                // 试算预览用"最近一次全开步骤的原始读数"；没测过就传 null，界面会说明原因
                _calibVm.SetRawSample(_vm.LastRawSample);
                await _debugVm.InitializeAsync();
                break;

            case WorkbenchPage.DeviceOps:
                // 运维页不暂停监控：它本身就在看设备健康
                _opsVm ??= _views.DeviceOps;
                DeviceOpsPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.Maintenance);
                DeviceOpsPage.Bind(_opsVm);
                await _opsVm.ActivateAsync();
                break;

            case WorkbenchPage.DatabaseMaintenance:
                // 维护中心只读库/文件，不接管硬件；测试中由各命令自行拒绝执行。
                _databaseMaintenanceVm ??= _views.DatabaseMaintenance;
                DatabaseMaintenancePage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.Maintenance);
                DatabaseMaintenancePage.Bind(_databaseMaintenanceVm);
                await _databaseMaintenanceVm.ActivateAsync();
                break;

            case WorkbenchPage.Quality:
                // 质量统计只读库，不占硬件，也不需要暂停监控
                _qualityVm ??= _views.QualityStats;
                _qualityVm.DrilldownRequested = OpenQualityDrilldownAsync;
                QualityPage.Bind(_qualityVm);
                await _qualityVm.ActivateAsync();
                break;

            case WorkbenchPage.UsersAudit:
                _usersVm ??= _views.UsersAudit;
                UsersAuditPage.Bind(_usersVm);
                await _usersVm.ActivateAsync();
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
            || TxtSerialNumber.IsKeyboardFocusWithin || !TxtSn.IsVisible)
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
            WorkbenchPage.CalibrationDebug => CalibrationDebugHost,
            WorkbenchPage.SystemSettings => SystemSettingsHost,
            WorkbenchPage.DeviceOps => DeviceOpsHost,
            WorkbenchPage.DatabaseMaintenance => DatabaseMaintenanceHost,
            WorkbenchPage.Quality => QualityHost,
            WorkbenchPage.UsersAudit => UsersAuditHost,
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

        _modelSettingsVm.CanEditModels = !_authEnabled || RolePermissions.Has(_session.Role, AppPermission.EditModels);
    }

    private async Task EnsureSystemSettingsLoadedAsync()
    {
        if (_systemSettingsVm == null)
        {
            _systemSettingsVm = _views.SystemSettings;
            await _systemSettingsVm.LoadAsync();
        }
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
            if (!EnsurePermission(AppPermission.EditModels)) return false;
            if (_modelSettingsVm == null) return false;
            if (!ModelSettingsPage.EnsureInputsValidForSave(out var message))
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
            if (!EnsurePermission(AppPermission.EditSystemSettings)) return false;
            if (_systemSettingsVm == null) return false;
            if (!_systemSettingsVm.ValidatePortSettings(out var systemError))
            {
                _systemSettingsVm.ShowValidationNotice(systemError);
                UiNotifier.ShowDialog(this, systemError, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (!await _systemSettingsVm.SaveAsync()) return false;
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
    private void OnNavCalibrationDebugClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.CalibrationDebug);
    private void OnNavSystemSettingsClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.SystemSettings);
    private void OnNavDeviceOpsClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.DeviceOps);
    private void OnNavDatabaseMaintenanceClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.DatabaseMaintenance);
    private void OnNavQualityClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.Quality);
    private void OnNavUsersAuditClick(object sender, RoutedEventArgs e) => Navigate(WorkbenchPage.UsersAudit);

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        UpdateMaximizeVisual();
        UpdateDisplayVisibility();
    }

    /// <summary>窗口最小化或被隐藏时暂停测试台实时数据显示（监控与安全判定仍按安全周期运行）。</summary>
    private void UpdateDisplayVisibility()
        => _vm.SetWindowDisplayVisible(_hasLoaded && IsVisible && WindowState != WindowState.Minimized);

    private void UpdateMaximizeVisual()
    {
        bool isFullScreen = WindowState == WindowState.Maximized;

        // 最大化铺满 rcMonitor 时压在任务栏之上；还原/最小化时恢复普通层级
        if (Topmost != isFullScreen)
            Topmost = isFullScreen;

        RootContainer.Margin = isFullScreen
            ? new Thickness(7)
            : new Thickness(0);

        if (TryFindResource(isFullScreen ? "Icon.Restore" : "Icon.Maximize") is Geometry geo)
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

        if (_vm.CurrentPage == WorkbenchPage.CalibrationDebug && _debugVm != null)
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
        }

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
            (System.Windows.Application.Current as App)?.CancelRestartRequest();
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
            (System.Windows.Application.Current as App)?.CancelRestartRequest();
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
        _idleTimer.Stop();
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            try { Close(); }
            catch (InvalidOperationException) { }
        }), DispatcherPriority.Background);
    }
}
