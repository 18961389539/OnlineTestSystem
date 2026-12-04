using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;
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
        var repo = _services.GetRequiredService<OnlineTestRepository>();
        var login = new LoginWindow(repo) { Owner = this };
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
        if (!await _vm.SaveModelAsync())
        {
            MessageBox.Show(_vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        if (_vm.SelectedModelRow == null) return;
        var confirm = MessageBox.Show(Loc.F("MsgConfirmDeleteModel", "Confirm delete model '{0}'?", _vm.SelectedModelRow.ModelName), Loc.T("TitleConfirm", "Confirm"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
        {
            await _vm.DeleteSelectedModelAsync();
        }
    }

    private async void OnSelectClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        if (!await _vm.SelectModelAsync())
        {
            MessageBox.Show(_vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnConfirmCombinationClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminLoggedIn()) return;
        if (!await _vm.ConfirmCombinationAsync())
        {
            MessageBox.Show(_vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
            MessageBox.Show(error, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await _vm.PersistActiveRuntimeAsync();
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
            MessageBox.Show(
                Loc.F("MsgLegacyImportResult", "Models added: {0}, models overwritten by legacy data: {1}, TestRecords: {2}, INI Loaded: {3}", res.ModelsImported, res.ModelsUpdated, res.RecordsImported, res.IniImported),
                Loc.T("TitleLegacyImport", "Legacy Import"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F("MsgImportFailed", "Import failed: {0}", ex.Message), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnDataGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedModelRow != null)
        {
            if (!EnsureAdminLoggedIn()) return;
            if (!await _vm.SelectModelAsync())
            {
                MessageBox.Show(_vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void OnReturnClick(object sender, RoutedEventArgs e) => Close();

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || !_vm.IsDirty) return;

        if (!_vm.IsAdminLoggedIn)
        {
            var choice = MessageBox.Show(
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
            MessageBox.Show(error, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Cancel = true;
            return;
        }

        e.Cancel = true;
        _allowClose = true;
        await _vm.PersistActiveRuntimeAsync();
        Close();
    }
}
