using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>历史记录原始曲线：按电压/功率/真空度绘制折线，并标出异常采样点。</summary>
public partial class HistoryCurveChart : UserControl, IThemeAware
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IEnumerable<TestCurvePoint>), typeof(HistoryCurveChart),
        new PropertyMetadata(null, OnDataChanged));

    public static readonly DependencyProperty MetricProperty = DependencyProperty.Register(
        nameof(Metric), typeof(string), typeof(HistoryCurveChart),
        new PropertyMetadata("Voltage", OnDataChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(HistoryCurveChart),
        new PropertyMetadata(string.Empty, OnDataChanged));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(HistoryCurveChart),
        new PropertyMetadata(string.Empty, OnDataChanged));

    private INotifyCollectionChanged? _observable;

    public HistoryCurveChart()
    {
        InitializeComponent();
        Loaded += (_, _) => Redraw();
    }

    public IEnumerable<TestCurvePoint>? Points
    {
        get => (IEnumerable<TestCurvePoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public string Metric
    {
        get => (string)GetValue(MetricProperty);
        set => SetValue(MetricProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    private static void OnDataChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not HistoryCurveChart chart) return;
        if (e.Property == PointsProperty)
        {
            if (chart._observable != null)
                chart._observable.CollectionChanged -= chart.OnCollectionChanged;
            chart._observable = e.NewValue as INotifyCollectionChanged;
            if (chart._observable != null)
                chart._observable.CollectionChanged += chart.OnCollectionChanged;
        }
        chart.Redraw();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Redraw();
    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    public void OnThemeChanged() => Redraw();

    private double? Select(TestCurvePoint point) => Metric switch
    {
        "Vacuum" => point.VacuumKpa,
        "Power" => point.PowerW,
        _ => point.VoltageV
    };

    internal void Redraw()
    {
        PlotCanvas.Children.Clear();
        var list = Points?.ToList() ?? new List<TestCurvePoint>();
        var values = list.Select(Select).Where(v => v.HasValue && double.IsFinite(v.Value))
            .Select(v => v!.Value).ToList();
        if (values.Count == 0)
        {
            TxtRange.Text = "—";
            return;
        }

        double min = values.Min();
        double max = values.Max();
        TxtRange.Text = $"{min:0.##} ~ {max:0.##} {Unit}";

        double w = PlotGrid.ActualWidth;
        double h = PlotGrid.ActualHeight;
        if (w < 12 || h < 12) return;

        double span = max - min;
        if (span < 1e-9) span = Math.Max(1.0, Math.Abs(max) * 0.01);
        double usableW = Math.Max(1, w - 4);
        double usableH = Math.Max(1, h - 8);

        var line = new Polyline
        {
            Stroke = TryFindResource("Brush.Info") as Brush ?? Brushes.SteelBlue,
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        };
        var abnormalBrush = TryFindResource("Brush.Fail") as Brush ?? Brushes.Red;
        int denom = Math.Max(1, list.Count - 1);

        for (int i = 0; i < list.Count; i++)
        {
            double? value = Select(list[i]);
            if (!value.HasValue || !double.IsFinite(value.Value)) continue;
            double x = list.Count == 1 ? w - 2 : 2 + (double)i / denom * usableW;
            double y = h - 4 - (value.Value - min) / span * usableH;
            line.Points.Add(new Point(x, y));
            if (list[i].IsAbnormal)
            {
                var dot = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = abnormalBrush,
                    ToolTip = string.IsNullOrWhiteSpace(list[i].QualityReason)
                        ? list[i].Quality
                        : list[i].QualityReason
                };
                Canvas.SetLeft(dot, x - 3);
                Canvas.SetTop(dot, y - 3);
                PlotCanvas.Children.Add(dot);
            }
        }
        PlotCanvas.Children.Insert(0, line);
    }
}
