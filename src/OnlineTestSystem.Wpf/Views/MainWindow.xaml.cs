using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;
using Serilog;

namespace OnlineTestSystem.Wpf.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly IServiceProvider _services;
    private bool _allowClose;
    private bool _isSavingBeforeClose;

    public MainWindow(MainViewModel vm, IServiceProvider services)
    {
        _vm = vm;
        _services = services;
        InitializeComponent();
        DataContext = vm;

        vm.ConfirmVoltageMismatchHandler = diff =>
            Dispatcher.InvokeAsync(() =>
            {
                var res = MessageBox.Show(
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
                var confirm = MessageBox.Show(
                    Loc.T("MsgResetStatsBody", "Reset shift statistics (Total / OK / NG / Pass Rate)? This cannot be undone."),
                    Loc.T("MsgResetStatsTitle", "Confirm Reset"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return false;

                var repo = _services.GetRequiredService<OnlineTestRepository>();
                var login = new LoginWindow(repo) { Owner = this };
                return login.ShowDialog() == true && login.IsAuthenticated;
            }).Task;

        Loaded += (_, _) => TxtSn.Focus();
        Activated += (_, _) =>
        {
            if (!TxtSerialNumber.IsKeyboardFocusWithin)
                TxtSn.Focus();
        };
        Closing += OnWindowClosing;
    }

    private async void OnParameterSettingClick(object sender, RoutedEventArgs e)
    {
        await _vm.PauseMonitoringAsync();
        try
        {
            var settingsVm = _services.GetRequiredService<ModelSettingsViewModel>();
            var win = new ModelSettingsWindow(settingsVm, _services, _vm) { Owner = this };
            win.ShowDialog();
        }
        finally
        {
            await _vm.ResumeMonitoringAsync();
            TxtSn.Focus();
        }
    }

    private void OnHistoryRecordClick(object sender, RoutedEventArgs e)
    {
        var queryVm = _services.GetRequiredService<HistoryQueryViewModel>();
        var win = new HistoryQueryWindow(queryVm, _services) { Owner = this };
        win.ShowDialog();
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        if (_isSavingBeforeClose)
        {
            e.Cancel = true;
            return;
        }

        if (_vm.IsTesting)
        {
            var confirm = MessageBox.Show(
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

        e.Cancel = true;
        _isSavingBeforeClose = true;
        try
        {
            await _vm.SaveSerialNumberAsync();
        }
        catch (Exception ex)
        {
            _isSavingBeforeClose = false;
            Log.Error(ex, "Failed to save serial number before closing");
            MessageBox.Show(
                Loc.F("MsgSaveSnFailed", "Failed to save the serial number. The application will remain open.\n{0}", ex.Message),
                Loc.T("TitleSaveError", "Save Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _allowClose = true;
        // 异步触发真正关闭；关闭流程中再次 Close 会抛 InvalidOperationException（历史日志里出现过），这里兜住。
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            try { Close(); }
            catch (InvalidOperationException) { }
        }), DispatcherPriority.Background);
    }
}
