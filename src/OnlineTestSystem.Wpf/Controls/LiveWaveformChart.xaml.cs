using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 主页实时曲线的一个采样点：功率（W）始终有值；风量/真空度为当前配方显示单位，
/// 尚未读取压力（待机、固定稳定等待）时为 null，曲线上留缺口，不拿 0 冒充实测。
/// </summary>
public readonly record struct WaveformSample(double Power, double? Flow = null, double? Vacuum = null);

public partial class LiveWaveformChart : UserControl, IThemeAware
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IEnumerable<WaveformSample>), typeof(LiveWaveformChart),
        new PropertyMetadata(null, OnSamplesChanged));

    public static readonly DependencyProperty FlowUnitProperty = DependencyProperty.Register(
        nameof(FlowUnit), typeof(string), typeof(LiveWaveformChart),
        new PropertyMetadata("L/s", OnUnitChanged));

    public static readonly DependencyProperty VacuumUnitProperty = DependencyProperty.Register(
        nameof(VacuumUnit), typeof(string), typeof(LiveWaveformChart),
        new PropertyMetadata("kPa", OnUnitChanged));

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

    /// <summary>风量显示单位（L/s、m³/min、CFM），由当前配方决定。</summary>
    public string FlowUnit
    {
        get => (string)GetValue(FlowUnitProperty);
        set => SetValue(FlowUnitProperty, value);
    }

    /// <summary>真空度显示单位（kPa、inH2O），由当前配方标准决定。</summary>
    public string VacuumUnit
    {
        get => (string)GetValue(VacuumUnitProperty);
        set => SetValue(VacuumUnitProperty, value);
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

    private static void OnUnitChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LiveWaveformChart chart) chart.Redraw();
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
                        && list.Any(s => IsNonZero(s.Power) || IsNonZero(s.Flow) || IsNonZero(s.Vacuum));
        UpdateLegend(list);
        if (!hasCurve)
        {
            ClearPlot();
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;

        double w = PlotGrid.ActualWidth;
        double h = PlotGrid.ActualHeight;
        if (w < 12 || h < 12) return;

        // 三条曲线单位不同，各自按本系列最大值归一化（沿用原功率/电流双曲线的口径）。
        double maxP = Math.Max(100, SeriesMax(list!, s => s.Power) * 1.15);
        double maxF = SeriesMax(list!, s => s.Flow);
        double maxV = SeriesMax(list!, s => s.Vacuum);
        if (maxF > 0) maxF *= 1.15;
        if (maxV > 0) maxV *= 1.15;

        var powerBrush = ThemeBrush.Get("Brush.Info", 0xFF1D4ED8);
        var flowBrush = ThemeBrush.Get("Brush.Pass", 0xFF009E73);
        var vacuumBrush = ThemeBrush.Get("Brush.Warning", 0xFFB45309);

        var powerPoints = BuildPowerPoints(list!, maxP, w, h);
        PowerLine.Stroke = powerBrush;
        PowerLine.Data = BuildSeriesGeometry(list!, s => s.Power, maxP, w, h);
        PowerAreaPath.Fill = powerBrush;
        PowerAreaPath.Data = BuildPowerAreaGeometry(powerPoints, h);

        FlowLine.Stroke = flowBrush;
        FlowLine.Data = BuildSeriesGeometry(list!, s => s.Flow, maxF, w, h);

        VacuumLine.Stroke = vacuumBrush;
        VacuumLine.Data = BuildSeriesGeometry(list!, s => s.Vacuum, maxV, w, h);
    }

    private void ClearPlot()
    {
        PowerLine.Data = null;
        FlowLine.Data = null;
        VacuumLine.Data = null;
        PowerAreaPath.Data = null;
    }

    private void UpdateLegend(IReadOnlyList<WaveformSample>? list)
    {
        double latestPower = 0;
        double? latestFlow = null;
        double? latestVacuum = null;
        if (list is { Count: > 0 })
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (double.IsFinite(list[i].Power))
                {
                    latestPower = list[i].Power;
                    break;
                }
            }
            for (int i = list.Count - 1; i >= 0 && (latestFlow is null || latestVacuum is null); i--)
            {
                if (latestFlow is null && list[i].Flow is { } flow && double.IsFinite(flow)) latestFlow = flow;
                if (latestVacuum is null && list[i].Vacuum is { } vacuum && double.IsFinite(vacuum)) latestVacuum = vacuum;
            }
        }

        string flowUnit = string.IsNullOrWhiteSpace(FlowUnit) ? "L/s" : FlowUnit;
        string vacuumUnit = string.IsNullOrWhiteSpace(VacuumUnit) ? "kPa" : VacuumUnit;
        TxtPowerValue.Text = $"{latestPower:0.0} W";
        TxtFlowValue.Text = latestFlow is { } f ? $"{f:0.00} {flowUnit}" : "—";
        TxtVacuumValue.Text = latestVacuum is { } v ? $"{v:0.00} {vacuumUnit}" : "—";
    }

    private static bool IsNonZero(double value) => double.IsFinite(value) && Math.Abs(value) > 1e-9;

    private static bool IsNonZero(double? value) => value is { } v && IsNonZero(v);

    private static double SeriesMax(IReadOnlyList<WaveformSample> list, Func<WaveformSample, double?> selector)
    {
        double max = 0;
        foreach (var sample in list)
        {
            if (selector(sample) is { } value && double.IsFinite(value) && value > max) max = value;
        }
        return max;
    }

    private static double XAt(int index, int count, double w)
    {
        if (count <= 1) return w - 2;
        double usableW = Math.Max(1, w - 4);
        return 2 + (double)index / (count - 1) * usableW;
    }

    private static double YAt(double value, double maxValue, double h)
        => h - Math.Clamp(value / maxValue, 0, 1) * (h - 6) - 3;

    private static PointCollection BuildPowerPoints(IReadOnlyList<WaveformSample> list, double maxP, double w, double h)
    {
        var points = new PointCollection(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            double power = double.IsFinite(list[i].Power) ? list[i].Power : 0;
            points.Add(new Point(XAt(i, list.Count, w), YAt(power, maxP, h)));
        }
        return points;
    }

    private static Geometry BuildPowerAreaGeometry(PointCollection powerPoints, double h)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(powerPoints[0].X, h), isFilled: true, isClosed: true);
            for (int i = 0; i < powerPoints.Count; i++)
                ctx.LineTo(powerPoints[i], isStroked: false, isSmoothJoin: true);
            ctx.LineTo(new Point(powerPoints[^1].X, h), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    /// <summary>
    /// 逐段构建曲线几何：null/非有限值处断开，不跨空白段连线；
    /// 连续有值的点连成一条折线，单点段保留为空图元（不画假的水平线）。
    /// </summary>
    private static Geometry? BuildSeriesGeometry(
        IReadOnlyList<WaveformSample> list,
        Func<WaveformSample, double?> selector,
        double maxValue,
        double w,
        double h)
    {
        if (maxValue <= 0) maxValue = 1;
        var geo = new StreamGeometry();
        bool any = false;
        using (var ctx = geo.Open())
        {
            bool figureOpen = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (selector(list[i]) is not { } raw || !double.IsFinite(raw))
                {
                    figureOpen = false;
                    continue;
                }

                var point = new Point(XAt(i, list.Count, w), YAt(raw, maxValue, h));
                if (!figureOpen)
                {
                    ctx.BeginFigure(point, isFilled: false, isClosed: false);
                    figureOpen = true;
                    any = true;
                }
                else
                {
                    ctx.LineTo(point, isStroked: true, isSmoothJoin: true);
                }
            }
        }
        if (!any) return null;
        geo.Freeze();
        return geo;
    }
}
