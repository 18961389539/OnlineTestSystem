using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>调试页实时趋势曲线：单指标按自身最小/最大归一化绘制，无数据时显示空态提示。</summary>
public partial class DebugTrendChart : UserControl
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IEnumerable<double>), typeof(DebugTrendChart),
        new PropertyMetadata(null, OnValuesChanged));

    private INotifyCollectionChanged? _observable;

    public DebugTrendChart()
    {
        InitializeComponent();
        Loaded += (_, _) => Redraw();
    }

    public IEnumerable<double>? Values
    {
        get => (IEnumerable<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DebugTrendChart chart) return;
        if (chart._observable != null)
            chart._observable.CollectionChanged -= chart.OnCollectionChanged;

        chart._observable = e.NewValue as INotifyCollectionChanged;
        if (chart._observable != null)
            chart._observable.CollectionChanged += chart.OnCollectionChanged;

        chart.Redraw();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Redraw();

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    internal void Redraw()
    {
        var list = Values?.Where(double.IsFinite).ToList();
        if (list is not { Count: > 0 })
        {
            TrendLine.Data = null;
            TrendArea.Data = null;
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;
        double w = PlotGrid.ActualWidth;
        double h = PlotGrid.ActualHeight;
        if (w < 12 || h < 12) return;

        double min = list.Min();
        double max = list.Max();
        if (Math.Abs(max - min) < 1e-9)
        {
            min -= 1;
            max += 1;
        }
        double span = max - min;

        var points = new PointCollection(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            double x = list.Count == 1
                ? w / 2
                : 3 + (double)i / (list.Count - 1) * Math.Max(1, w - 6);
            double y = h - 4 - (list[i] - min) / span * Math.Max(1, h - 8);
            points.Add(new Point(x, y));
        }

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
            for (int i = 1; i < points.Count; i++) ctx.LineTo(points[i], isStroked: true, isSmoothJoin: false);
        }
        line.Freeze();
        TrendLine.Data = line;

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, h), isFilled: true, isClosed: true);
            ctx.LineTo(points[0], isStroked: false, isSmoothJoin: false);
            for (int i = 1; i < points.Count; i++) ctx.LineTo(points[i], isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(points[^1].X, h), isStroked: false, isSmoothJoin: false);
        }
        area.Freeze();
        TrendArea.Data = area;
    }
}
