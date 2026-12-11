using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class UsersAuditPageView : UserControl
{
    private bool _newUserPanelWasVisible;

    public UsersAuditPageView()
    {
        InitializeComponent();
    }

    public void Bind(UsersAuditViewModel viewModel) => DataContext = viewModel;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!ShortcutCatalog.TryMatch(ShortcutScope.UsersAudit, e, out var shortcut)) return;
        if (shortcut.Id != ShortcutIds.CollapseNewUser) return;
        if (DataContext is not UsersAuditViewModel vm || !vm.IsNewUserExpanded) return;
        vm.ToggleNewUserCommand.Execute(null);
        e.Handled = true;
    }

    private void OnNewUserPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            _newUserPanelWasVisible = true;
            Dispatcher.BeginInvoke(() => NewUserNameBox.Focus(), DispatcherPriority.Input);
        }
        else if (_newUserPanelWasVisible)
        {
            _newUserPanelWasVisible = false;
            Dispatcher.BeginInvoke(() => NewUserButton.Focus(), DispatcherPriority.Input);
        }
    }
}
