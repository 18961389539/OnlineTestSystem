using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Converters;

public sealed class ChannelStateTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is DebugChannelState state
            ? state switch
            {
                DebugChannelState.On => Loc.T("LblChannelOn", "ON"),
                DebugChannelState.Off => Loc.T("LblChannelOff", "OFF"),
                // 未连接时用可读文案代替孤零零的"?"，避免被当成排版错误
                _ => Loc.T("LblChannelUnknown", "N/A")
            }
            : Loc.T("LblChannelUnknown", "N/A");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ChannelStateBrushConverter : IValueConverter
{
    private static Brush UnknownBrush => ThemeBrush.Get("Brush.TextMuted", 0xFF6B7280);
    private static Brush OnBrush => ThemeBrush.Get("Brush.Danger", 0xFFDC2626);
    private static Brush OffBrush => ThemeBrush.Get("Brush.SuccessOutline", 0xFF16A34A);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is DebugChannelState state
            ? state switch
            {
                DebugChannelState.On => OnBrush,
                DebugChannelState.Off => OffBrush,
                _ => UnknownBrush
            }
            : UnknownBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
