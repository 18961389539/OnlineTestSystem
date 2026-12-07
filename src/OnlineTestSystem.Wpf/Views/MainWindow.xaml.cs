using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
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
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using Serilog;

namespace OnlineTestSystem.Wpf.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly IServiceProvider _services;
    private readonly SessionService _session;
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
    private bool _allowClose;
    private bool _isSavingBeforeClose;
    private bool _monitoringPausedByNav;
    private bool _navResumeBlockedBySafety;

    private HistoryQueryViewModel? _historyVm;
    private ModelSettingsViewModel? _modelSettingsVm;
    private SystemSettingsViewModel? _systemSettingsVm;
    private CalibrationViewModel? _calibVm;
    private DeviceDebugViewModel? _debugVm;
    private DeviceOpsViewModel? _opsVm;
    private QualityStatsViewModel? _qualityVm;
    private UsersAuditViewModel? _usersVm;

    public MainWindow(MainViewModel vm, IServiceProvider services)
    {
        _vm = vm;
        _services = services;
        _session = services.GetService<SessionService>() ?? new SessionService();
        _audit = services.GetService<AuditLogger>();
        _lifetime = services.GetService<ApplicationLifetimeService>();
        _authEnabled = services.GetService<SessionService>() != null;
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

        vm.ConfirmVoltageMismatchHandler = diff =>
            Dispatcher.InvokeAsync(() =>
            {
                var res = UiNotifier.ShowDialog(
                    this,
                    Loc.F("MsgVoltageMismatch", "Difference between actual voltage and rated voltage {0:0}V, do you want to continue testing?\nPlease press 'Yes' to continue, and 'No' to modify the voltage.", diff),
                    Loc.T("TitleAlarm", "Alarm"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                return res == MessageBoxResult.Yes;
            }).Task;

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
            UpdateMaximizeVisual();
            TxtSn.Focus();
        };
        Activated += (_, _) =>
        {
            if (_vm.IsTestBenchPage && !TxtSerialNumber.IsKeyboardFocusWithin)
                TxtSn.Focus();
        };
        Closing += OnWindowClosing;

        // 切换语言后，把各 VM 里用 C# 拼接的文案也刷一遍，避免中英混排。
        App.LanguageChanged += OnLanguageChanged;

    }

    private void OnLanguageChanged(string language)
    {
        try
        {
            _vm.RefreshLocalizedText(language);
            _modelSettingsVm?.RefreshLocalizedText();
            _systemSettingsVm?.RefreshLocalizedText();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Refresh localized text failed");
        }
    }

    // ── 最大化时贴合"工作区"而不是整块屏幕 ──────────────────────────────
    // WindowStyle=None + WindowChrome 下，系统默认把窗口最大化到显示器全尺寸，
    // 任务栏会盖住页面最底部（实测 1216px vs 工作区 1140px）。用 WM_GETMINMAXINFO
    // 把最大尺寸/位置钳到 rcWork，底部流程步骤条才不会被任务栏吃掉。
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
            var work = info.rcWork;
            var screen = info.rcMonitor;

            // MaxPosition 是相对显示器左上角的偏移量
            mmi.MaxPosition.X = work.Left - screen.Left;
            mmi.MaxPosition.Y = work.Top - screen.Top;

            int width = Math.Max(320, work.Right - work.Left);
            int height = Math.Max(240, work.Bottom - work.Top);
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

        var accounts = _services.GetService<UserAccountService>();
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
        var accounts = _services.GetService<UserAccountService>();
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

    private async void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        AppearancePopup.IsOpen = false;
        await RequestThemeChangeAsync();
    }

    private void OnUiScaleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }
            || !double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale))
            return;

        App.ApplyUiScale(scale);
        AppearancePopup.IsOpen = false;
    }

    /// <summary>
    /// 主测试台全局扫码捕获：焦点不在文本输入控件时，把扫码枪字符重定向到条码框，
    /// 避免扫码内容落入按钮或丢失；空格留给键盘导航，不拦截。
    /// </summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!_vm.IsTestBenchPage || string.IsNullOrEmpty(e.Text) || e.Text == " ") return;
        if (e.Text.Any(char.IsControl) || IsTextInputFocused()) return;
        if (Keyboard.FocusedElement is not DependencyObject focused || Window.GetWindow(focused) != this) return;

        TxtSn.Focus();
        TxtSn.AppendText(e.Text);
        TxtSn.CaretIndex = TxtSn.Text.Length;
        e.Handled = true;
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

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control
            && _vm.CurrentPage == WorkbenchPage.Quality
            && _qualityVm != null)
        {
            int qualityTab = e.Key switch
            {
                Key.D1 or Key.NumPad1 => 0,
                Key.D2 or Key.NumPad2 => 1,
                Key.D3 or Key.NumPad3 => 2,
                Key.D4 or Key.NumPad4 => 3,
                Key.D5 or Key.NumPad5 => 4,
                _ => -1
            };
            if (qualityTab >= 0)
            {
                _qualityVm.SelectedTabIndex = qualityTab;
                e.Handled = true;
                return;
            }
        }

        if (Keyboard.Modifiers != ModifierKeys.Alt) return;

        int page = e.Key switch
        {
            Key.D1 or Key.NumPad1 => 1,
            Key.D2 or Key.NumPad2 => 2,
            Key.D3 or Key.NumPad3 => 3,
            Key.D4 or Key.NumPad4 => 4,
            Key.D5 or Key.NumPad5 => 5,
            Key.D6 or Key.NumPad6 => 6,
            Key.D7 or Key.NumPad7 => 7,
            Key.D8 or Key.NumPad8 => 8,
            _ => 0
        };
        if (page == 0) return;

        e.Handled = true;
        await SwitchPageAsync((WorkbenchPage)(page - 1));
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

        if (_vm.CurrentPage == WorkbenchPage.CalibrationDebug && _debugVm != null &&
            (_debugVm.Channel1State == DebugChannelState.On || _debugVm.Channel2State == DebugChannelState.On))
        {
            UiNotifier.ShowDialog(
                this,
                Loc.T("MsgThemeBlockedCylinder", "调试气缸仍在开启状态，请先关闭气缸再切换主题。"),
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
        if (_vm.CurrentPage == WorkbenchPage.DeviceOps)
            _opsVm?.PausePolling();

        if (_vm.CurrentPage == WorkbenchPage.CalibrationDebug && _debugVm != null)
        {
            if (_debugVm.Channel1State == DebugChannelState.On || _debugVm.Channel2State == DebugChannelState.On)
            {
                var leave = UiNotifier.ShowDialog(
                    this,
                    Loc.T("MsgDebugExitBody", "Cylinder channel is still ON. Make sure the bench is safe before leaving this page."),
                    Loc.T("MsgDebugExitTitle", "Cylinder still on"),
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
                Log.Warning(ex, "Outputs could not be confirmed OFF when switching to {Page}", target);
                var proceed = UiNotifier.ShowDialog(
                    this,
                    Loc.F("MsgUnsafeOutputsNavBody",
                        "Outputs could not be confirmed OFF:\n{0}\n\nThe bench will stay powered down and monitoring will remain paused. Continue anyway?",
                        ex.Message),
                    Loc.T("TitleHardwareSafety", "Hardware Safety"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) == MessageBoxResult.Yes;
                if (!proceed) return;
                _navResumeBlockedBySafety = true;
            }
            _monitoringPausedByNav = true;
        }

        switch (target)
        {
            case WorkbenchPage.History:
                _historyVm ??= _services.GetRequiredService<HistoryQueryViewModel>();
                HistoryPage.DataContext = _historyVm;
                break;

            case WorkbenchPage.ModelSettings:
                await EnsureModelSettingsLoadedAsync();
                ModelSettingsPage.DataContext = _modelSettingsVm;
                ModelSettingsPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.EditModels);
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
                    var accounts = _services.GetService<UserAccountService>();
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
                _calibVm ??= _services.GetRequiredService<CalibrationViewModel>();
                _debugVm ??= _services.GetRequiredService<DeviceDebugViewModel>();
                CalibrationDebugPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.EditCalibration);
                CalibrationDebugPage.BindViewModels(_calibVm, _debugVm);
                double.TryParse(_vm.RtVoltage, out double liveV);
                await _calibVm.LoadAsync(liveV, _vm.ActiveModel.RotateVol);
                await _debugVm.InitializeAsync();
                break;

            case WorkbenchPage.DeviceOps:
                // 运维页不暂停监控：它本身就在看设备健康
                _opsVm ??= _services.GetRequiredService<DeviceOpsViewModel>();
                DeviceOpsPage.EnsureAdminUnlocked = () => EnsurePermission(AppPermission.Maintenance);
                DeviceOpsPage.Bind(_opsVm);
                await _opsVm.ActivateAsync();
                break;

            case WorkbenchPage.Quality:
                // 质量统计只读库，不占硬件，也不需要暂停监控
                _qualityVm ??= _services.GetRequiredService<QualityStatsViewModel>();
                QualityPage.Bind(_qualityVm);
                await _qualityVm.ActivateAsync();
                break;

            case WorkbenchPage.UsersAudit:
                _usersVm ??= _services.GetRequiredService<UsersAuditViewModel>();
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
            _modelSettingsVm = _services.GetRequiredService<ModelSettingsViewModel>();
            await _modelSettingsVm.LoadAsync();
        }

        _modelSettingsVm.IsAdminLoggedIn = !_authEnabled || _session.Has(AppPermission.EditModels);
    }

    private async Task EnsureSystemSettingsLoadedAsync()
    {
        if (_systemSettingsVm == null)
        {
            _systemSettingsVm = _services.GetRequiredService<SystemSettingsViewModel>();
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
            if (!_modelSettingsVm.ValidateModelFields(out var modelError))
            {
                _modelSettingsVm.ShowValidationNotice(modelError);
                UiNotifier.ShowDialog(this, modelError, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (!await _modelSettingsVm.SaveModelAsync()) return false;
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

    private async void OnNavTestBenchClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.TestBench);
    private async void OnNavHistoryClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.History);
    private async void OnNavModelSettingsClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.ModelSettings);
    private async void OnNavCalibrationDebugClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.CalibrationDebug);
    private async void OnNavSystemSettingsClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.SystemSettings);
    private async void OnNavDeviceOpsClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.DeviceOps);
    private async void OnNavQualityClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.Quality);
    private async void OnNavUsersAuditClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.UsersAudit);

    private void OnWindowStateChanged(object? sender, EventArgs e) => UpdateMaximizeVisual();

    private void UpdateMaximizeVisual()
    {
        RootContainer.Margin = WindowState == WindowState.Maximized
            ? new Thickness(7)
            : new Thickness(0);

        if (TryFindResource(WindowState == WindowState.Maximized ? "Icon.Restore" : "Icon.Maximize") is Geometry geo)
            MaxRestoreIcon.Data = geo;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_hasLoaded || _allowClose) return;
        if (_isSavingBeforeClose)
        {
            e.Cancel = true;
            return;
        }

        if (_vm.IsTesting)
        {
            var confirm = UiNotifier.ShowDialog(
                this,
                Loc.T("MsgConfirmExit", "A test is currently in progress. Stop and exit?"),
                Loc.T("TitleConfirmExit", "Confirm Exit"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        if (_vm.CurrentPage == WorkbenchPage.CalibrationDebug && _debugVm != null)
        {
            if (_debugVm.Channel1State == DebugChannelState.On || _debugVm.Channel2State == DebugChannelState.On)
            {
                var confirmLeave = UiNotifier.ShowDialog(
                    this,
                    Loc.T("MsgDebugExitBody", "Cylinder channel is still ON. Make sure the bench is safe before leaving."),
                    Loc.T("MsgDebugExitTitle", "Cylinder still on"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (confirmLeave != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        if (!await ConfirmSaveDirtySettingsAsync())
        {
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        _isSavingBeforeClose = true;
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
            _isSavingBeforeClose = false;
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
            if (forceExit != MessageBoxResult.Yes)
                return;
        }
        catch (Exception ex)
        {
            _isSavingBeforeClose = false;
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
                    ex.Message),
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
