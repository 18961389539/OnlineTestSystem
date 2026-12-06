using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views;

public partial class ModelSettingsWindow : Window
{
    private readonly ModelSettingsViewModel _vm;
    private readonly IServiceProvider _services;
    private readonly MainViewModel _mainVm;
    private bool _allowClose;

    public ModelSettingsWindow(ModelSettingsViewModel vm, IServiceProvider services, MainViewModel mainVm)
    {
        _vm = vm;
        _services = services;
        _mainVm = mainVm;
        InitializeComponent();
        DataContext = vm;

        Loaded += async (_, _) =>
        {
            await vm.LoadAsync();
        };
        Closing += OnWindowClosing;
    }

    private bool EnsureAdminLoggedIn()
    {
        if (_vm.IsAdminLoggedIn) return true;

        var accounts = _services.GetService<UserAccountService>();
        var session = _services.GetService<SessionService>();
        if (accounts == null || session == null) return false;

        var login = new LoginWindow(accounts, session) { Owner = this };
        if (login.ShowDialog() == true && login.IsAuthenticated)
        {
            _vm.IsAdminLoggedIn = true;
            return true;
        }
        return false;
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        await _vm.SaveModelAsync();
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        if (_vm.SelectedModelRow == null) return;
        var confirm = UiNotifier.ShowDialog(this, Loc.F("MsgConfirmDeleteModel", "Confirm delete model '{0}'?", _vm.SelectedModelRow.ModelName), Loc.T("TitleConfirm", "Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
        {
            await _vm.DeleteSelectedModelAsync();
        }
    }

    private async void OnSelectClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        await _vm.SelectModelAsync();
    }

    private async void OnConfirmCombinationClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        await _vm.ConfirmCombinationAsync();
    }

    private void OnCalibrationClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        var calibVm = _services.GetRequiredService<CalibrationViewModel>();
        double.TryParse(_mainVm.RtVoltage, out double v);
        var win = new CalibrationWindow(calibVm, v, _vm.RotateVol) { Owner = this };
        win.ShowDialog();
    }

    private async void OnDebugClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        if (!_vm.ValidateModelFields(out var error))
        {
            _vm.ShowValidationNotice(error);
            return;
        }
        if (!await _vm.PersistActiveRuntimeAsync()) return;
        var dbgVm = _services.GetRequiredService<DeviceDebugViewModel>();
        var win = new DeviceDebugWindow(dbgVm) { Owner = this };
        win.ShowDialog();
        await dbgVm.CleanupAsync();
    }

    private async void OnImportLegacyClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        var dlg = new OpenFolderDialog { Title = Loc.T("MsgSelectLegacyFolder", "Select Legacy VB6 Project Folder (with .ini and .sql)") };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var res = await _vm.ImportLegacyAsync(dlg.FolderName);
            UiNotifier.ShowDialog(
                this,
                Loc.F("MsgLegacyImportResult", "Models added: {0}, models overwritten by legacy data: {1}, TestRecords: {2}, INI Loaded: {3}", res.ModelsImported, res.ModelsUpdated, res.RecordsImported, res.IniImported),
                Loc.T("TitleLegacyImport", "Legacy Import"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(this, Loc.F("MsgImportFailed", "Import failed: {0}", ex.Message), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnDataGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedModelRow != null)
        {
            if (!EnsureAdminLoggedIn()) return;
            await _vm.SelectModelAsync();
        }
    }

    /// <summary>Esc 关闭窗口（替代原“返回”按钮）；有未保存修改时仍会走关闭确认。</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || !_vm.IsDirty) return;

        if (!_vm.IsAdminLoggedIn)
        {
            var choice = UiNotifier.ShowDialog(
                this,
                Loc.T("MsgSaveSettingsOnClose", "Save modified settings before closing? (Requires admin login; click 'No' to discard changes.)"),
                Loc.T("TitleSaveSettings", "Save Settings"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);
            if (choice == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (choice == MessageBoxResult.No)
            {
                _allowClose = true;
                return;
            }
            if (!EnsureAdminLoggedIn())
            {
                e.Cancel = true;
                return;
            }
        }

        if (!_vm.ValidateModelFields(out var error))
        {
            _vm.ShowValidationNotice(error);
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        if (!await _vm.PersistActiveRuntimeAsync()) return;
        _allowClose = true;
        Close();
    }
}
