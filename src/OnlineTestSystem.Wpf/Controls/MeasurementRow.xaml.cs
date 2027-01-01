using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 测量项行：左侧名称、中间实测值与判定 + 公差标尺、右侧上下限。
/// 通过依赖属性绑定，支持舒适行与紧凑行两套模板，由中栏自适应布局统一切换。
/// </summary>
public partial class MeasurementRow : UserControl, IThemeAware
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(MeasurementRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(MeasurementRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(MeasuredField), typeof(MeasurementRow),
        new PropertyMetadata(MeasuredField.Empty, OnGaugeInputChanged));

    public static readonly DependencyProperty UpperProperty = DependencyProperty.Register(
        nameof(Upper), typeof(string), typeof(MeasurementRow),
        new PropertyMetadata(string.Empty, OnGaugeInputChanged));

    public static readonly DependencyProperty LowerProperty = DependencyProperty.Register(
        nameof(Lower), typeof(string), typeof(MeasurementRow),
        new PropertyMetadata(string.Empty, OnGaugeInputChanged));

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(MeasurementRow),
        new PropertyMetadata(false, OnGaugeInputChanged));

    public double MarkerFraction { get; private set; } = -1;
    public bool IsNearLimit { get; private set; }

    public MeasurementRow()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateGauge();
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public MeasuredField Value
    {
        get => (MeasuredField)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Upper
    {
        get => (string)GetValue(UpperProperty);
        set => SetValue(UpperProperty, value);
    }

    public string Lower
    {
        get => (string)GetValue(LowerProperty);
        set => SetValue(LowerProperty, value);
    }

    /// <summary>项数较多、视口放不下时为 true，切换为紧凑行模板。</summary>
    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    private static void OnGaugeInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MeasurementRow row) row.UpdateGauge();
    }

    private void OnGaugeSizeChanged(object sender, SizeChangedEventArgs e) => UpdateGauge();

    public void OnThemeChanged() => UpdateGauge();

    internal void UpdateGauge()
    {
        var field = Value;
        if (field == null || field.Status == JudgementStatus.NotTested
            || !TryParseNumber(Lower, out double lo)
            || !TryParseNumber(Upper, out double hi)
            || hi <= lo)
        {
            MarkerFraction = -1;
            IsNearLimit = false;
            MarkerDot.Visibility = Visibility.Collapsed;
            CompactMarkerDot.Visibility = Visibility.Collapsed;
            return;
        }

        double span = hi - lo;
        double ratio = (field.RawValue - lo) / span;
        double fraction = ratio switch
        {
            < 0 => Math.Clamp(0.20 + ratio * 0.17, 0.03, 0.19),
            > 1 => Math.Clamp(0.80 + (ratio - 1.0) * 0.17, 0.81, 0.97),
            _ => 0.20 + ratio * 0.60
        };

        MarkerFraction = fraction;
        IsNearLimit = field.Status == JudgementStatus.Ok && (ratio <= 0.10 || ratio >= 0.90);

        var markerBrush = field.Status == JudgementStatus.Ng
            ? ThemeBrush.Get("Brush.Fail", 0xFFD55E00)
            : IsNearLimit
                ? ThemeBrush.Get("Brush.WarningStrong", 0xFF9A5B0B)
                : ThemeBrush.Get("Brush.Pass", 0xFF009E73);
        MarkerDot.Fill = markerBrush;
        CompactMarkerDot.Fill = markerBrush;

        PlaceMarker(GaugeHost, MarkerDot, MarkerDot.Width, fraction);
        PlaceMarker(CompactGaugeHost, CompactMarkerDot, CompactMarkerDot.Width, fraction);
    }

    private static void PlaceMarker(FrameworkElement host, System.Windows.Shapes.Ellipse dot, double dotSize, double fraction)
    {
        double width = host.ActualWidth;
        if (width > 8)
        {
            double left = Math.Clamp(fraction * width - dotSize / 2.0, 0, Math.Max(0, width - dotSize));
            Canvas.SetLeft(dot, left);
        }
        dot.Visibility = Visibility.Visible;
    }

    private static bool TryParseNumber(string? text, out double value)
        => double.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
}
