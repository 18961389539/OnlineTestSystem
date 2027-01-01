using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Converters;

/// <summary>
/// 操作状态语义色：成功=蓝绿、提示=信息蓝、警告=琥珀、错误=朱红、无=中性。
/// 与判定色同一套文字专用色阶（Theme.xaml 的 *Text 语义资源），深色主题随资源切换。
/// </summary>
public sealed class OperationStatusBrushConverter : IValueConverter
{
    private static Brush Success => ThemeBrush.Get("Brush.PassText", 0xFF007A5A);
    private static Brush Info => ThemeBrush.Get("Brush.InfoDeep", 0xFF1E40AF);
    private static Brush Warning => ThemeBrush.Get("Brush.WarningText", 0xFF92400E);
    private static Brush Error => ThemeBrush.Get("Brush.DangerText", 0xFFB91C1C);
    private static Brush Neutral => ThemeBrush.Get("Brush.TextSecondary", 0xFF1F2937);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is OperationStatusKind kind
            ? kind switch
            {
                OperationStatusKind.Success => Success,
                OperationStatusKind.Info => Info,
                OperationStatusKind.Warning => Warning,
                OperationStatusKind.Error => Error,
                _ => Neutral
            }
            : Neutral;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
