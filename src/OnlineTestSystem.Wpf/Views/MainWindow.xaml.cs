using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using Serilog;

namespace OnlineTestSystem.Wpf.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly IServiceProvider _services;
    private bool _hasLoaded;
    private bool _allowClose;
    private bool _isSavingBeforeClose;
    private bool _monitoringPausedByNav;

    private HistoryQueryViewModel? _historyVm;
    private ModelSettingsViewModel? _modelSettingsVm;
    private CalibrationViewModel? _calibVm;
    private DeviceDebugViewModel? _debugVm;

    public MainWindow(MainViewModel vm, IServiceProvider services)
    {
        _vm = vm;
        _services = services;
        InitializeComponent();
        DataContext = vm;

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
                return EnsureAdminUnlocked();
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
    }

    private bool EnsureAdminUnlocked()
    {
        if (_vm.IsAdminUnlocked) return true;
        var repo = _services.GetRequiredService<OnlineTestRepository>();
        var login = new LoginWindow(repo) { Owner = this };
        if (login.ShowDialog() == true && login.IsAuthenticated)
        {
            _vm.IsAdminUnlocked = true;
            if (_modelSettingsVm != null) _modelSettingsVm.IsAdminLoggedIn = true;
            UiNotifier.Success(Loc.T("MsgAdminUnlocked", "Administrator mode unlocked."));
            return true;
        }
        return false;
    }

    private void OnAdminToggleClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsAdminUnlocked)
        {
            _vm.IsAdminUnlocked = false;
            if (_modelSettingsVm != null) _modelSettingsVm.IsAdminLoggedIn = false;
            UiNotifier.Info(Loc.T("MsgAdminLocked", "Switched to Operator mode."));
        }
        else
        {
            EnsureAdminUnlocked();
        }
    }

    private async Task SwitchPageAsync(WorkbenchPage target)
    {
        if (_vm.CurrentPage == target) return;
        if (!_vm.CanSwitchPage && target != WorkbenchPage.TestBench) return;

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

        if (_vm.CurrentPage is WorkbenchPage.ModelSettings or WorkbenchPage.SystemSettings
            && _modelSettingsVm is { IsDirty: true })
        {
            if (!await ConfirmSaveDirtySettingsAsync()) return;
        }

        bool targetNeedsHardwareExclusive = target is WorkbenchPage.ModelSettings or WorkbenchPage.CalibrationDebug or WorkbenchPage.SystemSettings;
        if (targetNeedsHardwareExclusive && !_monitoringPausedByNav)
        {
            await _vm.PauseMonitoringAsync();
            _monitoringPausedByNav = true;
        }

        switch (target)
        {
            case WorkbenchPage.History:
                _historyVm ??= _services.GetRequiredService<HistoryQueryViewModel>();
                HistoryPage.DataContext = _historyVm;
                HistoryPage.EnsureAdminUnlocked = EnsureAdminUnlocked;
                break;

            case WorkbenchPage.ModelSettings:
                await EnsureModelSettingsLoadedAsync();
                ModelSettingsPage.DataContext = _modelSettingsVm;
                ModelSettingsPage.EnsureAdminUnlocked = EnsureAdminUnlocked;
                ModelSettingsPage.OnModelSettingsCommittedAsync = () => _vm.ReloadConfigurationAsync();
                break;

            case WorkbenchPage.SystemSettings:
                await EnsureModelSettingsLoadedAsync();
                SystemSettingsPage.DataContext = _modelSettingsVm;
                SystemSettingsPage.EnsureAdminUnlocked = EnsureAdminUnlocked;
                SystemSettingsPage.ToggleThemeRequested = () => _vm.ToggleThemeCommand.Execute(null);
                SystemSettingsPage.ChangePasswordRequested = () =>
                {
                    var repo = _services.GetRequiredService<OnlineTestRepository>();
                    new ChangePasswordWindow(repo) { Owner = this }.ShowDialog();
                };
                SystemSettingsPage.OnSettingsSavedAsync = () => _vm.ReloadConfigurationAsync();
                break;

            case WorkbenchPage.CalibrationDebug:
                if (!EnsureAdminUnlocked()) return;
                _calibVm ??= _services.GetRequiredService<CalibrationViewModel>();
                _debugVm ??= _services.GetRequiredService<DeviceDebugViewModel>();
                CalibrationDebugPage.EnsureAdminUnlocked = EnsureAdminUnlocked;
                CalibrationDebugPage.BindViewModels(_calibVm, _debugVm);
                double.TryParse(_vm.RtVoltage, out double liveV);
                await _calibVm.LoadAsync(liveV, _vm.ActiveModel.RotateVol);
                await _debugVm.InitializeAsync();
                break;
        }

        _vm.CurrentPage = target;

        if (!targetNeedsHardwareExclusive && _monitoringPausedByNav)
        {
            _monitoringPausedByNav = false;
            await _vm.ResumeMonitoringAsync();
        }

        if (target == WorkbenchPage.TestBench)
            TxtSn.Focus();
    }

    private async Task EnsureModelSettingsLoadedAsync()
    {
        if (_modelSettingsVm == null)
        {
            _modelSettingsVm = _services.GetRequiredService<ModelSettingsViewModel>();
        }
        _modelSettingsVm.IsAdminLoggedIn = _vm.IsAdminUnlocked;
        await _modelSettingsVm.LoadAsync();
    }

    private async Task<bool> ConfirmSaveDirtySettingsAsync()
    {
        if (_modelSettingsVm == null || !_modelSettingsVm.IsDirty) return true;

        var choice = UiNotifier.ShowDialog(
            this,
            Loc.T("MsgSaveSettingsOnClose", "Save modified settings before leaving? (Requires admin login; click 'No' to discard changes.)"),
            Loc.T("TitleSaveSettings", "Save Settings"),
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return false;
        if (choice == MessageBoxResult.No) return true;
        if (!EnsureAdminUnlocked()) return false;
        if (!_modelSettingsVm.ValidateModelFields(out var error))
        {
            _modelSettingsVm.ShowValidationNotice(error);
            UiNotifier.ShowDialog(this, error, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        await _modelSettingsVm.PersistActiveRuntimeAsync();
        await _vm.ReloadConfigurationAsync();
        UiNotifier.Success(Loc.T("MsgCombinationSaved", "Settings saved."));
        return true;
    }

    private async void OnNavTestBenchClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.TestBench);
    private async void OnNavHistoryClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.History);
    private async void OnNavModelSettingsClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.ModelSettings);
    private async void OnNavCalibrationDebugClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.CalibrationDebug);
    private async void OnNavSystemSettingsClick(object sender, RoutedEventArgs e) => await SwitchPageAsync(WorkbenchPage.SystemSettings);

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

        e.Cancel = true;
        _isSavingBeforeClose = true;
        try
        {
            if (_debugVm != null) await _debugVm.CleanupAsync();
            await _vm.SaveSerialNumberAsync();
        }
        catch (Exception ex)
        {
            _isSavingBeforeClose = false;
            Log.Error(ex, "Failed to save serial number before closing");
            UiNotifier.ShowDialog(
                this,
                Loc.F("MsgSaveSnFailed", "Failed to save the serial number. The application will remain open.\n{0}", ex.Message),
                Loc.T("TitleSaveError", "Save Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _allowClose = true;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            try { Close(); }
            catch (InvalidOperationException) { }
        }), DispatcherPriority.Background);
    }
}
