using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class SystemSettingsPageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }
    public Action? ToggleThemeRequested { get; set; }
    public Action? ChangePasswordRequested { get; set; }
    public Func<Task>? OnSettingsSavedAsync { get; set; }

    public SystemSettingsPageView()
    {
        InitializeComponent();
    }

    private async void OnSaveSystemSettingsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (await vm.ConfirmCombinationAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            if (OnSettingsSavedAsync != null) await OnSettingsSavedAsync();
        }
        else
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), vm.StatusNotice, Loc.T("TitleValidation", "Validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e) => ToggleThemeRequested?.Invoke();

    private void OnChangePasswordClick(object sender, RoutedEventArgs e) => ChangePasswordRequested?.Invoke();
}
