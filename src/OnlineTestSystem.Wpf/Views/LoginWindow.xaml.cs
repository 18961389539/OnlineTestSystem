using System.Windows;
using System.Windows.Threading;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 账号登录。失败锁定按账号落库（见 <see cref="UserAccountService"/>），
/// 关掉窗口重开也绕不过去，所以这里只负责提示与倒计时。
/// </summary>
public partial class LoginWindow : Window
{
    private readonly UserAccountService _accounts;
    private readonly SessionService _session;
    private readonly LoginPreferencesService _preferences;
    private readonly bool _enforcePasswordChange;
    private DispatcherTimer? _lockTimer;

    public bool IsAuthenticated { get; private set; }

    public AppUser? User { get; private set; }

    public LoginWindow(
        UserAccountService accounts,
        SessionService session,
        LoginPreferencesService? preferences = null,
        bool? enforcePasswordChange = null)
    {
        _accounts = accounts;
        _session = session;
        _preferences = preferences ?? new LoginPreferencesService();
        // 未显式传入时跟随全局策略；默认 false，现场不会因为账号残留标志被拦住改密。
        _enforcePasswordChange = enforcePasswordChange ?? App.ForcePasswordChangeOnLogin;
        InitializeComponent();
        TxtVersion.Text = $"OnlineTestSystem · v{ReportTextsProvider.SoftwareVersion}";
        Loaded += (_, _) =>
        {
            string? remembered = _preferences.LoadUserName();
            if (!string.IsNullOrWhiteSpace(remembered))
            {
                TxtUser.Text = remembered;
                ChkRememberUser.IsChecked = true;
            }
            UpdateCapsLockHint();
            TxtUser.Focus();
            TxtUser.SelectAll();
        };
        PreviewKeyUp += (_, _) => UpdateCapsLockHint();
    }

    private string CurrentPassword => ChkShowPassword.IsChecked == true ? TxtPasswordVisible.Text : PwdBox.Password;

    private void UpdateCapsLockHint()
        => TxtCaps.Visibility = Console.CapsLock ? Visibility.Visible : Visibility.Collapsed;

    private void OnUserChanged(object sender, RoutedEventArgs e) => HideError();

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ChkShowPassword.IsChecked == true && TxtPasswordVisible.Text != PwdBox.Password)
            TxtPasswordVisible.Text = PwdBox.Password;
        HideError();
    }

    private void OnVisiblePasswordChanged(object sender, RoutedEventArgs e)
    {
        if (ChkShowPassword.IsChecked == true && PwdBox.Password != TxtPasswordVisible.Text)
            PwdBox.Password = TxtPasswordVisible.Text;
        HideError();
    }

    private void OnTogglePasswordClick(object sender, RoutedEventArgs e)
    {
        bool show = ChkShowPassword.IsChecked == true;
        if (show)
        {
            TxtPasswordVisible.Text = PwdBox.Password;
            TxtPasswordVisible.Visibility = Visibility.Visible;
            PwdBox.Visibility = Visibility.Collapsed;
            TxtPasswordVisible.Focus();
            TxtPasswordVisible.SelectAll();
        }
        else
        {
            PwdBox.Password = TxtPasswordVisible.Text;
            PwdBox.Visibility = Visibility.Visible;
            TxtPasswordVisible.Visibility = Visibility.Collapsed;
            PwdBox.Focus();
        }
    }

    private void OnRememberUserClick(object sender, RoutedEventArgs e)
        => _preferences.SaveUserName(ChkRememberUser.IsChecked == true ? TxtUser.Text : null);

    private void HideError()
    {
        if (_lockTimer == null) TxtError.Visibility = Visibility.Collapsed;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ConfirmAsync, Loc.T("WinLoginTitle", "Sign in"));

    private async Task ConfirmAsync()
    {
        string userName = TxtUser.Text.Trim();
        if (userName.Length == 0)
        {
            ShowError(Loc.T("AuthErrUserName", "Enter a user name."));
            TxtUser.Focus();
            return;
        }

        var result = await _accounts.LoginAsync(userName, CurrentPassword);
        if (!result.Success || result.User == null)
        {
            PwdBox.Clear();
            TxtPasswordVisible.Clear();
            ShowError(Describe(result));

            if (result.ErrorKey == "AuthErrLocked" && result.RemainingSeconds > 0)
                StartLockCountdown(result.RemainingSeconds);
            else
                PwdBox.Focus();

            return;
        }

        _preferences.SaveUserName(ChkRememberUser.IsChecked == true ? userName : null);
        User = result.User;
        IsAuthenticated = true;
        _session.SignIn(result.User);

        if (_enforcePasswordChange && result.User.MustChangePassword)
        {
            // 仅当现场配置显式开启强制改密时才拦截；默认关闭。
            var change = new ChangePasswordWindow(_accounts, result.User.Id, force: true) { Owner = this };

            if (change.ShowDialog() != true)
            {
                // 改密未确认就退出（异常关闭、进程被结束等）：撤销已建立的会话，
                // 否则默认口令账号仍被视为已登录，绕过的是整个权限隔离。
                _session.SignOut();
                User = null;
                IsAuthenticated = false;
                ShowError(Loc.T("AuthForceChange", "You must change the default password before continuing."));
                return;
            }

            var refreshed = await _accounts.GetByIdAsync(result.User.Id);
            if (refreshed != null) _session.RefreshUser(refreshed);
        }

        DialogResult = true;
        Close();
    }

    private static string Describe(LoginResult result) => result.ErrorKey switch
    {
        "AuthErrLocked" => Loc.F("AuthErrLocked", "Account locked. Retry in {0} second(s).", result.RemainingSeconds),
        "AuthErrBadPassword" => Loc.F("AuthErrBadPassword", "Incorrect password. {0} attempt(s) left.", result.AttemptsLeft),
        "AuthErrInactive" => Loc.T("AuthErrInactive", "This account is disabled."),
        _ => Loc.T("AuthErrUnknownUser", "Unknown user name or password.")
    };

    private void StartLockCountdown(int seconds)
    {
        DateTime until = DateTime.Now.AddSeconds(seconds);

        PwdBox.IsEnabled = false;
        TxtPasswordVisible.IsEnabled = false;
        ChkShowPassword.IsEnabled = false;
        BtnConfirm.IsEnabled = false;

        _lockTimer?.Stop();
        _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _lockTimer.Tick += (_, _) =>
        {
            int left = (int)Math.Ceiling((until - DateTime.Now).TotalSeconds);
            if (left <= 0)
            {
                StopLockCountdown();
                TxtError.Visibility = Visibility.Collapsed;
                PwdBox.Clear();
                TxtPasswordVisible.Clear();
                if (ChkShowPassword.IsChecked == true) TxtPasswordVisible.Focus();
                else PwdBox.Focus();
                return;
            }
            ShowError(Loc.F("AuthErrLocked", "Account locked. Retry in {0} second(s).", left));
        };
        _lockTimer.Start();
        ShowError(Loc.F("AuthErrLocked", "Account locked. Retry in {0} second(s).", seconds));
    }

    private void StopLockCountdown()
    {
        _lockTimer?.Stop();
        _lockTimer = null;
        PwdBox.IsEnabled = true;
        TxtPasswordVisible.IsEnabled = true;
        ChkShowPassword.IsEnabled = true;
        BtnConfirm.IsEnabled = true;
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        StopLockCountdown();
        base.OnClosed(e);
    }
}
