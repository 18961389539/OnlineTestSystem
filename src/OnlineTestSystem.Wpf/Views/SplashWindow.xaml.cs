using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        TxtVersion.Text = Loc.F("SplashVersion", "Version: v{0}", ReportTextsProvider.SoftwareVersion);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
                DragMove();
        };
    }

    /// <summary>更新启动阶段文案与进度（0~1）。非 UI 线程调用时自动切回 UI 线程。</summary>
    public void SetStatus(string text, double progress)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => SetStatus(text, progress));
            return;
        }

        double clamped = Math.Clamp(progress, 0, 1);
        TxtStatus.Text = text;
        TxtPercent.Text = $"{Math.Round(clamped * 100):0}%";

        var accentKey = clamped >= 1.0 ? "Brush.Pass" : "Brush.Info";
        if (TryFindResource(accentKey) is Brush accentBrush)
            BarProgress.Foreground = accentBrush;

        var anim = new DoubleAnimation(clamped, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BarProgress.BeginAnimation(RangeBase.ValueProperty, anim);
    }
}
