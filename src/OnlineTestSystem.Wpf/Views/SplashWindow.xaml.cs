using System.Windows;

namespace OnlineTestSystem.Wpf.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
    }

    /// <summary>更新启动阶段文案与进度（0~1）。非 UI 线程调用时自动切回 UI 线程。</summary>
    public void SetStatus(string text, double progress)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => SetStatus(text, progress));
            return;
        }

        TxtStatus.Text = text;
        BarProgress.Value = Math.Clamp(progress, 0, 1);
    }
}
