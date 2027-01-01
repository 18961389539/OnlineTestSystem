using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Converters;

/// <summary>
/// 判定前景色。采用 Okabe-Ito 色盲友好色板：合格=蓝绿、超差=朱红、未测=中性灰。
/// 蓝绿/朱红在红绿色盲（protanopia / deuteranopia）下仍可区分，避免原纯绿/纯红冲突。
/// 这里取的是文字专用色阶（PassText / FailText），在白底与浅色判定底上都有 ≥ 4.5:1 对比度。
/// 颜色之外仍有符号（JudgementSymbolConverter）与文字（OverallDisplay / NgReasonText）冗余。
/// </summary>
public sealed class JudgementBrushConverter : IValueConverter
{
    private static Brush NotTestedBrush => ThemeBrush.Get("Brush.TextDisabled", 0xFF6B7280);
    private static Brush OkBrush => ThemeBrush.Get("Brush.PassText", 0xFF007A5A);
    private static Brush NgBrush => ThemeBrush.Get("Brush.FailText", 0xFFB54A00);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is JudgementStatus status
            ? status switch
            {
                JudgementStatus.Ok => OkBrush,
                JudgementStatus.Ng => NgBrush,
                _ => NotTestedBrush
            }
            : NotTestedBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// 测量项底色：未测白、合格浅蓝绿、超差浅橙，与前景色同色系（Okabe-Ito 浅色阶）。
/// </summary>
public sealed class JudgementBackgroundConverter : IValueConverter
{
    private static Brush DefaultBrush => ThemeBrush.Get("Brush.Surface", 0xFFFFFFFF);
    private static Brush OkBrush => ThemeBrush.Get("Brush.PassSurface", 0xFFE7F6F0);
    private static Brush NgBrush => ThemeBrush.Get("Brush.FailSurface", 0xFFFAECE7);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is JudgementStatus status
            ? status switch
            {
                JudgementStatus.Ok => OkBrush,
                JudgementStatus.Ng => NgBrush,
                _ => DefaultBrush
            }
            : DefaultBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// 判定符号：未测 —、合格 ✓、超差 ✗。
/// 三种状态都有可见符号，与颜色、文字构成完整冗余编码，不依赖任何单一通道。
/// </summary>
public sealed class JudgementSymbolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is JudgementStatus status
            ? status switch
            {
                JudgementStatus.Ok => "✓",
                JudgementStatus.Ng => "✗",
                _ => "—"
            }
            : "—";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>良率颜色：≥95% 蓝绿、80~95% 琥珀、&lt;80% 朱红。输入形如 "96.5%"。</summary>
public sealed class PassRateBrushConverter : IValueConverter
{
    private static Brush HighBrush => ThemeBrush.Get("Brush.PassText", 0xFF007A5A);
    private static Brush MidBrush => ThemeBrush.Get("Brush.WarningStrong", 0xFF9A5B0B);
    private static Brush LowBrush => ThemeBrush.Get("Brush.FailText", 0xFFB54A00);
    private static Brush NeutralBrush => ThemeBrush.Get("Brush.TextMuted", 0xFF374151);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string text = value?.ToString() ?? string.Empty;
        // "—" 表示尚无产量，用中性色而不是当成 0% 报警
        if (!double.TryParse(text.TrimEnd('%'), NumberStyles.Any, culture, out double rate)) return NeutralBrush;
        return rate >= 95 ? HighBrush : rate >= 80 ? MidBrush : LowBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string s && s == "Invert") flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? !b : true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? !b : false;
}
