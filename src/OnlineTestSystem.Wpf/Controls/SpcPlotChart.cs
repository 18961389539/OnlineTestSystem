using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// SPC 控制图：绘制统计控制限（UCL / CL / LCL，红色/蓝色虚线，标注在左侧）、
/// 规格限（USL / LSL，琥珀色点线，标注在右侧）与逐点折线，异常点高亮。
/// 规格限与控制限使用不同颜色、线型与标注位置，避免现场把两者混为一谈。
/// </summary>
public sealed class SpcPlotChart : FrameworkElement, IThemeAware
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(SpcControlSeries), typeof(SpcPlotChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public void OnThemeChanged() => InvalidateVisual();

    public static readonly DependencyProperty LslProperty = DependencyProperty.Register(
        nameof(Lsl), typeof(double?), typeof(SpcPlotChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UslProperty = DependencyProperty.Register(
        nameof(Usl), typeof(double?), typeof(SpcPlotChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SpcControlSeries? Series
    {
        get => (SpcControlSeries?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public double? Lsl
    {
        get => (double?)GetValue(LslProperty);
        set => SetValue(LslProperty, value);
    }

    public double? Usl
    {
        get => (double?)GetValue(UslProperty);
        set => SetValue(UslProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var series = Series;
        double w = ActualWidth;
        double h = ActualHeight;
        if (series == null || !series.HasPoints || w < 80 || h < 60) return;

        const double left = 68, right = 18, top = 12, bottom = 24;
        double plotW = w - left - right;
        double plotH = h - top - bottom;
        if (plotW <= 8 || plotH <= 8) return;

        var points = series.Points;

        // Y 轴按数据与控制限自适应：规格限通常远宽于过程波动，
        // 强行纳入会把控制限压成一条直线；规格限仅在落入视野时绘制，
        // 完整数值在文字区另行展示（规格限 LSL/USL 与统计控制限分开）。
        double yMin = points.Min(p => p.Value);
        double yMax = points.Max(p => p.Value);
        yMin = Math.Min(yMin, Math.Min(series.LowerControlLimit, series.UpperControlLimit));
        yMax = Math.Max(yMax, Math.Max(series.LowerControlLimit, series.UpperControlLimit));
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
        var clPen = new Pen(ThemeBrush.Get("Brush.Info", 0xFF1D4ED8), 1.1) { DashStyle = DashStyles.Dash };
        var controlPen = new Pen(ThemeBrush.Get("Brush.Danger", 0xFFDC2626), 1.0) { DashStyle = DashStyles.Dash };
        var specPen = new Pen(ThemeBrush.Get("Brush.Warning", 0xFFB45309), 1.0) { DashStyle = DashStyles.Dot };
        axisPen.Freeze();
        linePen.Freeze();
        clPen.Freeze();
        controlPen.Freeze();
        specPen.Freeze();

        // 规格限（判定用）：点线 + 右侧标注，与统计控制限明确区分。
        if (Usl is double uslLine && double.IsFinite(uslLine))
            DrawSpecLine(dc, "USL", uslLine, specPen, textBrush, pixelsPerDip, left, plotW, ToY, yMin, yMax);
        if (Lsl is double lslLine && double.IsFinite(lslLine))
            DrawSpecLine(dc, "LSL", lslLine, specPen, textBrush, pixelsPerDip, left, plotW, ToY, yMin, yMax);

        // 统计控制限（过程波动）：虚线 + 左侧标注；数值相同的线不重复标注（如 CUSUM 的 0 基线）。
        DrawGuide(dc, "UCL", series.UpperControlLimit, controlPen, textBrush, pixelsPerDip, left, plotW, ToY);
        if (!Near(series.LowerControlLimit, series.UpperControlLimit))
            DrawGuide(dc, "LCL", series.LowerControlLimit, controlPen, textBrush, pixelsPerDip, left, plotW, ToY);
        if (!Near(series.CenterLine, series.UpperControlLimit) && !Near(series.CenterLine, series.LowerControlLimit))
            DrawGuide(dc, "CL", series.CenterLine, clPen, textBrush, pixelsPerDip, left, plotW, ToY);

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
            double radius = violation ? 4.4 : 2.5;
            dc.DrawEllipse(violation ? violationFill : normalFill, null,
                new Point(ToX(i), ToY(points[i].Value)), radius, radius);
        }

        DrawAxisTime(dc, points[0].Time, new Point(left, top + plotH + 4), textBrush, pixelsPerDip, TextAlignment.Left);
        if (points.Count > 1)
            DrawAxisTime(dc, points[^1].Time, new Point(left + plotW, top + plotH + 4), textBrush, pixelsPerDip, TextAlignment.Right);
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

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

    private static void DrawSpecLine(
        DrawingContext dc,
        string label,
        double value,
        Pen pen,
        Brush textBrush,
        double pixelsPerDip,
        double left,
        double plotW,
        Func<double, double> toY,
        double yMin,
        double yMax)
    {
        if (value < yMin || value > yMax) return;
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
        dc.DrawText(text, new Point(left + plotW - text.Width - 2, y - text.Height - 1));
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
