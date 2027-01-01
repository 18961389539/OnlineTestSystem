using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

public readonly record struct WaveformSample(double Power, double Current);

public partial class LiveWaveformChart : UserControl, IThemeAware
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IEnumerable<WaveformSample>), typeof(LiveWaveformChart),
        new PropertyMetadata(null, OnSamplesChanged));

    private INotifyCollectionChanged? _observable;

    public LiveWaveformChart()
    {
        InitializeComponent();
        Loaded += (_, _) => Redraw();
    }

    public IEnumerable<WaveformSample>? Samples
    {
        get => (IEnumerable<WaveformSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    private static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not LiveWaveformChart chart) return;
        if (chart._observable != null)
            chart._observable.CollectionChanged -= chart.OnCollectionChanged;

        chart._observable = e.NewValue as INotifyCollectionChanged;
        if (chart._observable != null)
            chart._observable.CollectionChanged += chart.OnCollectionChanged;

        chart.Redraw();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Redraw();

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    public void OnThemeChanged() => Redraw();

    internal void Redraw()
    {
        var list = Samples?.ToList();
        // 真机待机时采样集合可能已有一条 (0, 0) 占位采样：此时同样是「还没有曲线」，
        // 不能按非空处理，否则空态提示被隐藏、只剩一块空白网格。
        bool hasCurve = list is { Count: > 0 }
                        && list.Any(s => Math.Abs(s.Power) > 1e-9 || Math.Abs(s.Current) > 1e-9);
        if (!hasCurve)
        {
            PowerLine.Points.Clear();
            CurrentLine.Points.Clear();
            PowerAreaPath.Data = null;
            TxtPowerPeak.Text = "0 W";
            TxtCurrentPeak.Text = "0 A";
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;
        double latestP = list[^1].Power;
        double latestC = list[^1].Current;
        TxtPowerPeak.Text = $"{latestP:0.0} W";
        TxtCurrentPeak.Text = $"{latestC:0.00} A";

        double w = PlotGrid.ActualWidth;
        double h = PlotGrid.ActualHeight;
        if (w < 12 || h < 12) return;

        double maxP = Math.Max(100, list.Max(s => s.Power) * 1.15);
        double maxC = Math.Max(1.0, list.Max(s => s.Current) * 1.15);

        var powerPoints = new PointCollection(list.Count);
        var currentPoints = new PointCollection(list.Count);

        int denom = Math.Max(1, list.Count - 1);
        double usableW = Math.Max(1, w - 4);
        for (int i = 0; i < list.Count; i++)
        {
            double x = list.Count == 1 ? w - 2 : 2 + (double)i / denom * usableW;
            double py = h - Math.Clamp(list[i].Power / maxP, 0, 1) * (h - 6) - 3;
            double cy = h - Math.Clamp(list[i].Current / maxC, 0, 1) * (h - 6) - 3;
            powerPoints.Add(new Point(x, py));
            currentPoints.Add(new Point(x, cy));
        }

        var powerBrush = ThemeBrush.Get("Brush.Info", 0xFF1D4ED8);
        var currentBrush = ThemeBrush.Get("Brush.Fail", 0xFFD55E00);

        PowerLine.Stroke = powerBrush;
        PowerLine.Points = powerPoints;

        CurrentLine.Stroke = currentBrush;
        CurrentLine.Points = currentPoints;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(powerPoints[0].X, h), isFilled: true, isClosed: true);
            for (int i = 0; i < powerPoints.Count; i++)
                ctx.LineTo(powerPoints[i], isStroked: false, isSmoothJoin: true);
            ctx.LineTo(new Point(powerPoints[^1].X, h), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        PowerAreaPath.Fill = powerBrush;
        PowerAreaPath.Data = geo;
    }
}
