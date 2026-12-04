using System.Windows;
using System.Windows.Threading;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf;

namespace OnlineTestSystem.Wpf.Views;

public partial class LoginWindow : Window
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(30);

    // 失败次数与锁定截止时间做成进程级静态：关闭窗口重开也无法绕过锁定。
    private static int s_failedAttempts;
    private static DateTime s_lockedUntil = DateTime.MinValue;

    private readonly OnlineTestRepository _repo;
    private DispatcherTimer? _lockTimer;

    public bool IsAuthenticated { get; private set; }

    public LoginWindow(OnlineTestRepository repo)
    {
        _repo = repo;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            UpdateCapsLockHint();
            PwdBox.Focus();
            if (IsLocked) StartLockCountdown();
        };
        PreviewKeyUp += (_, _) => UpdateCapsLockHint();
    }

    private static bool IsLocked => DateTime.Now < s_lockedUntil;

    private void UpdateCapsLockHint()
        => TxtCaps.Visibility = Console.CapsLock ? Visibility.Visible : Visibility.Collapsed;

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        // 用户开始输入就清掉旧的错误提示，避免"错一次红一片"。
        if (TxtError.Visibility == Visibility.Visible && !IsLocked)
            TxtError.Visibility = Visibility.Collapsed;
    }

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (IsLocked)
        {
            StartLockCountdown();
            return;
        }

        if (await _repo.VerifyPasswordAsync(PwdBox.Password))
        {
            s_failedAttempts = 0;
            s_lockedUntil = DateTime.MinValue;
            IsAuthenticated = true;
            DialogResult = true;
            Close();
            return;
        }

        s_failedAttempts++;
        PwdBox.Clear();

        if (s_failedAttempts >= MaxAttempts)
        {
            s_failedAttempts = 0;
            s_lockedUntil = DateTime.Now + LockDuration;
            StartLockCountdown();
        }
        else
        {
            ShowError(Loc.F("MsgPwdWrongAttempts", "Incorrect password. {0} attempt(s) left.",
                MaxAttempts - s_failedAttempts));
        }

        if (!IsLocked) PwdBox.Focus();
    }

    private void StartLockCountdown()
    {
        PwdBox.IsEnabled = false;
        BtnConfirm.IsEnabled = false;

        _lockTimer?.Stop();
        _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _lockTimer.Tick += (_, _) =>
        {
            int left = (int)Math.Ceiling((s_lockedUntil - DateTime.Now).TotalSeconds);
            if (left <= 0)
            {
                _lockTimer?.Stop();
                _lockTimer = null;
                PwdBox.IsEnabled = true;
                BtnConfirm.IsEnabled = true;
                TxtError.Visibility = Visibility.Collapsed;
                PwdBox.Clear();
                PwdBox.Focus();
                return;
            }
            ShowError(Loc.F("MsgPwdLocked", "Too many failed attempts. Please retry in {0} second(s).", left));
        };
        _lockTimer.Start();
        ShowError(Loc.F("MsgPwdLocked", "Too many failed attempts. Please retry in {0} second(s).",
            (int)Math.Ceiling((s_lockedUntil - DateTime.Now).TotalSeconds)));
    }

    private void ShowError(string message)
    {
        TxtError.Text = message;
        TxtError.Visibility = Visibility.Visible;
    }

    private void OnAmendClick(object sender, RoutedEventArgs e)
    {
        var dlg = new ChangePasswordWindow(_repo) { Owner = this };
        dlg.ShowDialog();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _lockTimer?.Stop();
        _lockTimer = null;
        base.OnClosed(e);
    }
}
