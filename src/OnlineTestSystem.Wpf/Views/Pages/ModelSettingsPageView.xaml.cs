using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using OnlineTestSystem.Core.Services;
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
            await ReloadAfterCommitAsync();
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
            if (await vm.DeleteSelectedModelAsync())
                UiNotifier.Info(vm.StatusNotice);
            else
                UiNotifier.Warning(vm.StatusNotice);
        }
    }

    private async void OnSelectClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.SelectModelAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            await ReloadAfterCommitAsync();
        }
    }

    private async void OnConfirmCombinationClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.ConfirmCombinationAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            await ReloadAfterCommitAsync();
        }
    }

    private async void OnDataGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || vm.SelectedModelRow == null) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.SelectModelAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            await ReloadAfterCommitAsync();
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
            await ReloadAfterCommitAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), Loc.F("MsgImportFailed", "Import failed: {0}", ConfigErrorText.Describe(ex)), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 保存/切换配方后必须重载运行时配置，让引擎换上新口径。
    /// 重载可能因为配方不满足 <see cref="TestConfigurationValidator"/> 而抛异常——
    /// 保存本身已经成功，这类异常不能冒到全局处理器（那里只会弹笼统的「Unexpected error」），
    /// 否则现场看不出到底是配方哪一项不合规。
    /// </summary>
    private async Task ReloadAfterCommitAsync()
    {
        if (OnModelSettingsCommittedAsync == null) return;
        try
        {
            await OnModelSettingsCommittedAsync();
        }
        catch (TestConfigurationException ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigReloadFailed",
                    "Saved, but the runtime configuration was rejected:\n{0}\n\nFix the recipe and save again.",
                    ConfigErrorText.Describe(ex)),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigReloadError",
                    "Saved, but reloading the runtime configuration failed:\n{0}",
                    ConfigErrorText.Describe(ex)),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
