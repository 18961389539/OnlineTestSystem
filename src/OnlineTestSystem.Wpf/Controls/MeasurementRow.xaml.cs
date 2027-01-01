using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 测量项行：左侧名称、中间实测值与判定 + 公差标尺、右侧上下限。
/// 通过依赖属性绑定，主界面六行测量项共享同一套布局与判定配色。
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

        MarkerDot.Fill = field.Status == JudgementStatus.Ng
            ? ThemeBrush.Get("Brush.Fail", 0xFFD55E00)
            : IsNearLimit
                ? ThemeBrush.Get("Brush.WarningStrong", 0xFFBA7517)
                : ThemeBrush.Get("Brush.Pass", 0xFF0072B2);

        double width = GaugeHost.ActualWidth;
        if (width > 8)
        {
            double left = Math.Clamp(fraction * width - MarkerDot.Width / 2.0, 0, Math.Max(0, width - MarkerDot.Width));
            Canvas.SetLeft(MarkerDot, left);
        }
        MarkerDot.Visibility = Visibility.Visible;
    }

    private static bool TryParseNumber(string? text, out double value)
        => double.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
}
