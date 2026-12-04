using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class ModelSettingsPageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }
    public Func<Task>? OnModelSettingsCommittedAsync { get; set; }

    public ModelSettingsPageView()
    {
        InitializeComponent();
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.SaveModelAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnModelSettingsCommittedAsync != null) await OnModelSettingsCommittedAsync();
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || vm.SelectedModelRow == null) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        var confirm = UiNotifier.ShowDialog(
            Window.GetWindow(this),
            Loc.F("MsgConfirmDeleteModel", "Confirm delete model '{0}'?", vm.SelectedModelRow.ModelName),
            Loc.T("TitleConfirm", "Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes)
        {
            await vm.DeleteSelectedModelAsync();
            UiNotifier.Info(vm.StatusNotice);
        }
    }

    private async void OnSelectClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.SelectModelAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnModelSettingsCommittedAsync != null) await OnModelSettingsCommittedAsync();
        }
    }

    private async void OnConfirmCombinationClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.ConfirmCombinationAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnModelSettingsCommittedAsync != null) await OnModelSettingsCommittedAsync();
        }
    }

    private async void OnDataGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || vm.SelectedModelRow == null) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.SelectModelAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnModelSettingsCommittedAsync != null) await OnModelSettingsCommittedAsync();
        }
    }

    private async void OnImportLegacyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        var dlg = new OpenFolderDialog { Title = Loc.T("MsgSelectLegacyFolder", "Select Legacy VB6 Project Folder (with .ini and .sql)") };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var res = await vm.ImportLegacyAsync(dlg.FolderName);
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgLegacyImportResult", "Models added: {0}, models overwritten by legacy data: {1}, TestRecords: {2}, INI Loaded: {3}", res.ModelsImported, res.ModelsUpdated, res.RecordsImported, res.IniImported),
                Loc.T("TitleLegacyImport", "Legacy Import"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            if (OnModelSettingsCommittedAsync != null) await OnModelSettingsCommittedAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), Loc.F("MsgImportFailed", "Import failed: {0}", ex.Message), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
