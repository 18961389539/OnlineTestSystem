using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

public partial class HistoryTrendChart : UserControl, IThemeAware
{
    public static readonly DependencyProperty OkCountProperty = DependencyProperty.Register(
        nameof(OkCount), typeof(int), typeof(HistoryTrendChart), new PropertyMetadata(0, OnCountsChanged));

    public static readonly DependencyProperty NgCountProperty = DependencyProperty.Register(
        nameof(NgCount), typeof(int), typeof(HistoryTrendChart), new PropertyMetadata(0, OnCountsChanged));

    public HistoryTrendChart()
    {
        InitializeComponent();
        UpdateBar();
    }

    public int OkCount
    {
        get => (int)GetValue(OkCountProperty);
        set => SetValue(OkCountProperty, value);
    }

    public int NgCount
    {
        get => (int)GetValue(NgCountProperty);
        set => SetValue(NgCountProperty, value);
    }

    private static void OnCountsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HistoryTrendChart chart) chart.UpdateBar();
    }

    public void OnThemeChanged() => UpdateBar();

    private void UpdateBar()
    {
        int ok = Math.Max(0, OkCount);
        int ng = Math.Max(0, NgCount);
        int total = ok + ng;

        TxtOk.Text = $"OK {ok}";
        TxtNg.Text = $"NG {ng}";

        if (total == 0)
        {
            ColOk.Width = new GridLength(0, GridUnitType.Star);
            ColNg.Width = new GridLength(0, GridUnitType.Star);
            // 保留中性轨道而不是把整条比例条隐藏，否则页头只剩一根孤立短横线。
            RatioBar.Visibility = Visibility.Collapsed;
            BarHost.Visibility = Visibility.Visible;
            TxtNoData.Visibility = Visibility.Visible;
            TxtRate.Text = "—";
            TxtRate.Foreground = ThemeBrush.Get("Brush.TextMuted", 0xFF6B7280);
            TxtRate.ToolTip = Loc.T("TipHistoryStats", "OK / NG share of the visible records");
            return;
        }

        RatioBar.Visibility = Visibility.Visible;
        BarHost.Visibility = Visibility.Visible;
        TxtNoData.Visibility = Visibility.Collapsed;
        ColOk.Width = new GridLength(ok, GridUnitType.Star);
        ColNg.Width = new GridLength(ng, GridUnitType.Star);
        // 注意：这里必须是 0.0 而不是 0.1。
        // 自定义数字格式里 1 是字面量，不是小数位；0.1 会把 89.8 显示为 901。
        double rate = ok * 100.0 / total;
        TxtRate.Text = $"{rate:0.0}%";
        TxtRate.Foreground = ThemeBrush.Get(
            rate >= 95 ? "Brush.PassText" : rate >= 80 ? "Brush.WarningStrong" : "Brush.FailText",
            0xFF007A5A);
        TxtRate.ToolTip = Loc.T("TipHistoryStats", "OK / NG share of the visible records");
    }
}
