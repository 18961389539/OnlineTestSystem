using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf;

namespace OnlineTestSystem.Wpf.Controls;

public partial class HistoryTrendChart : UserControl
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
        TxtRate.Text = $"{ok * 100.0 / total:0.1}%";
        TxtRate.Foreground = ThemeBrush.Get(
            ok * 100.0 / total >= 95 ? "Brush.Pass" : ok * 100.0 / total >= 80 ? "Brush.WarningStrong" : "Brush.Fail",
            0xFF009E73);
        TxtRate.ToolTip = Loc.T("TipHistoryStats", "OK / NG share of the visible records");
    }
}
