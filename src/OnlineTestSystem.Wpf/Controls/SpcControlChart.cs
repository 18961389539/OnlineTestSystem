using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// SPC（X-MR）控制图：绘制中心线、±3σ 控制限与逐点折线，越界点以告警色高亮。
/// 直接用 OnRender 绘制，避免为一张小图再套一层模板；配色取 Theme.xaml 语义资源，
/// 找不到资源时用同值兜底，保证设计器/单测无 Application 时也能出图。
/// </summary>
public sealed class SpcControlChart : FrameworkElement, IThemeAware
{
    public static readonly DependencyProperty ChartProperty = DependencyProperty.Register(
        nameof(Chart), typeof(SpcChart), typeof(SpcControlChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public void OnThemeChanged() => InvalidateVisual();

    public SpcChart? Chart
    {
        get => (SpcChart?)GetValue(ChartProperty);
        set => SetValue(ChartProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var chart = Chart;
        double w = ActualWidth;
        double h = ActualHeight;
        if (chart == null || !chart.HasPoints || w < 60 || h < 60) return;

        const double left = 68, right = 14, top = 10, bottom = 22;
        double plotW = w - left - right;
        double plotH = h - top - bottom;
        if (plotW <= 8 || plotH <= 8) return;

        var points = chart.Points;

        // Y 轴范围同时覆盖数据与控制限，并留出边距，避免控制限贴着边框。
        double yMin = Math.Min(points.Min(p => p.Value), chart.Lcl);
        double yMax = Math.Max(points.Max(p => p.Value), chart.Ucl);
        if (yMax - yMin < 1e-9)
        {
            yMax += 1;
            yMin -= 1;
        }
        double pad = (yMax - yMin) * 0.08;
        yMin -= pad;
        yMax += pad;

        double ToY(double value) => top + (yMax - value) / (yMax - yMin) * plotH;
        double ToX(int index) => points.Count == 1
            ? left + plotW / 2
            : left + (double)index / (points.Count - 1) * plotW;

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var textBrush = ThemeBrush.Get("Brush.TextMuted", 0xFF374151);
        var axisPen = new Pen(ThemeBrush.Get("Brush.DividerStrong", 0xFFCBD5E1), 1);
        var linePen = new Pen(ThemeBrush.Get("Brush.TextSecondary", 0xFF1F2937), 1.4);
        var clPen = new Pen(ThemeBrush.Get("Brush.Info", 0xFF1D4ED8), 1.2) { DashStyle = DashStyles.Dash };
        var limitPen = new Pen(ThemeBrush.Get("Brush.Danger", 0xFFDC2626), 1.0) { DashStyle = DashStyles.Dash };
        axisPen.Freeze();
        linePen.Freeze();
        clPen.Freeze();
        limitPen.Freeze();

        DrawGuide(dc, "UCL", chart.Ucl, limitPen, textBrush, pixelsPerDip, left, plotW, ToY);
        DrawGuide(dc, "CL", chart.CenterLine, clPen, textBrush, pixelsPerDip, left, plotW, ToY);
        DrawGuide(dc, "LCL", chart.Lcl, limitPen, textBrush, pixelsPerDip, left, plotW, ToY);

        dc.DrawLine(axisPen, new Point(left, top), new Point(left, top + plotH));
        dc.DrawLine(axisPen, new Point(left, top + plotH), new Point(left + plotW, top + plotH));

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(ToX(0), ToY(points[0].Value)), isFilled: false, isClosed: false);
            for (int i = 1; i < points.Count; i++)
                ctx.LineTo(new Point(ToX(i), ToY(points[i].Value)), isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, linePen, geometry);

        var normalFill = ThemeBrush.Get("Brush.Info", 0xFF1D4ED8);
        var violationFill = ThemeBrush.Get("Brush.Danger", 0xFFDC2626);
        for (int i = 0; i < points.Count; i++)
        {
            bool violation = points[i].IsViolation;
            double radius = violation ? 4.5 : 2.6;
            dc.DrawEllipse(violation ? violationFill : normalFill, null,
                new Point(ToX(i), ToY(points[i].Value)), radius, radius);
        }

        // X 轴两端标时间，让「偏移发生在什么时候」一目了然。
        DrawAxisTime(dc, points[0].Time, new Point(left, top + plotH + 4), textBrush, pixelsPerDip, TextAlignment.Left);
        if (points.Count > 1)
            DrawAxisTime(dc, points[^1].Time, new Point(left + plotW, top + plotH + 4), textBrush, pixelsPerDip, TextAlignment.Right);
    }

    private static void DrawGuide(
        DrawingContext dc,
        string label,
        double value,
        Pen pen,
        Brush textBrush,
        double pixelsPerDip,
        double left,
        double plotW,
        Func<double, double> toY)
    {
        double y = toY(value);
        dc.DrawLine(pen, new Point(left, y), new Point(left + plotW, y));

        var text = new FormattedText(
            $"{label} {value.ToString("0.###", CultureInfo.InvariantCulture)}",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            10,
            textBrush,
            pixelsPerDip);
        dc.DrawText(text, new Point(4, y - text.Height / 2));
    }

    private static void DrawAxisTime(
        DrawingContext dc,
        DateTime time,
        Point anchor,
        Brush textBrush,
        double pixelsPerDip,
        TextAlignment alignment)
    {
        var text = new FormattedText(
            time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),
            10,
            textBrush,
            pixelsPerDip);

        dc.DrawText(text, new Point(anchor.X - (alignment == TextAlignment.Right ? text.Width : 0), anchor.Y));
    }
}
