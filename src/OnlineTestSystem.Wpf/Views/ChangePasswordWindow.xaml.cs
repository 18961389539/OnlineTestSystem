using System.Windows;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

public partial class ChangePasswordWindow : Window
{
    private readonly OnlineTestRepository _repo;

    public ChangePasswordWindow(OnlineTestRepository repo)
    {
        _repo = repo;
        InitializeComponent();
        Loaded += (_, _) => OldPwdBox.Focus();
    }

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (NewPwdBox.Password.Trim() != ConfirmPwdBox.Password.Trim() || string.IsNullOrWhiteSpace(NewPwdBox.Password))
        {
            UiNotifier.ShowDialog(this, Loc.T("MsgPwdMismatch", "The two new passwords do not match."), Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (await _repo.ChangePasswordAsync(OldPwdBox.Password, NewPwdBox.Password))
        {
            UiNotifier.ShowDialog(this, Loc.T("MsgPwdUpdated", "Password updated successfully."), Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        else
        {
            UiNotifier.ShowDialog(this, Loc.T("MsgOldPwdWrong", "Old password is incorrect."), Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
            OldPwdBox.Clear();
            NewPwdBox.Clear();
            ConfirmPwdBox.Clear();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
