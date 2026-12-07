using System.Windows;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 修改自己的口令。force=true 用于「首次登录必须改密」：不提供取消按钮。
/// </summary>
public partial class ChangePasswordWindow : Window
{
    private readonly UserAccountService _accounts;
    private readonly int _userId;
    private readonly bool _force;

    public ChangePasswordWindow(UserAccountService accounts, int userId, bool force = false)
    {
        _accounts = accounts;
        _userId = userId;
        _force = force;

        InitializeComponent();

        if (force)
        {
            BtnCancel.Visibility = Visibility.Collapsed;
            TxtHint.Visibility = Visibility.Visible;
        }

        Loaded += (_, _) => OldPwdBox.Focus();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ConfirmAsync, Loc.T("WinChangePwdTitle", "Change Password"));

    private async Task ConfirmAsync()
    {
        string newPassword = NewPwdBox.Password.Trim();

        if (newPassword != ConfirmPwdBox.Password.Trim() || string.IsNullOrWhiteSpace(newPassword))
        {
            ShowError(Loc.T("MsgPwdMismatch", "The two new passwords do not match."));
            return;
        }

        var (ok, errorKey) = await _accounts.ChangeOwnPasswordAsync(_userId, OldPwdBox.Password, newPassword);
        if (ok)
        {
            TxtError.Visibility = Visibility.Collapsed;
            UiNotifier.ShowDialog(this, Loc.T("MsgPwdUpdated", "Password updated successfully."),
                Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);

            // 必须先置 DialogResult：强制改密模式下 OnClosing 会拦截「未确认」的关闭，
            // 否则改密成功后窗口会被自己的防绕过逻辑卡住。
            DialogResult = true;
            Close();
            return;
        }

        ShowError(Describe(errorKey));
        OldPwdBox.Clear();
        NewPwdBox.Clear();
        ConfirmPwdBox.Clear();
        OldPwdBox.Focus();
    }

    private static string Describe(string errorKey) => errorKey switch
    {
        "AuthErrOldPassword" => Loc.T("AuthErrOldPassword", "The current password is incorrect."),
        "AuthErrPwdShort" => Loc.F("AuthErrPwdShort", "The password must have at least {0} characters.",
            UserAccountService.MinPasswordLength),
        "AuthErrPwdWeak" => Loc.T("AuthErrPwdWeak", "This password is too easy to guess."),
        "AuthErrPwdSame" => Loc.T("AuthErrPwdSame", "The new password must differ from the current one."),
        _ => Loc.T("MsgOldPwdWrong", "Old password is incorrect.")
    };

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_force) return; // 强制改密不允许绕过
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_force && DialogResult != true && IsLoaded)
        {
            // 关窗等同于取消：强制改密时拦住，提示必须先改口令
            e.Cancel = true;
            ShowError(Loc.T("AuthForceChange", "You must change the default password before continuing."));
        }
        base.OnClosing(e);
    }
}
