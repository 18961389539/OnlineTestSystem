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
                DebugChannelState.On => "ON",
                DebugChannelState.Off => "OFF",
                _ => "?"
            }
            : "?";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class ChannelStateBrushConverter : IValueConverter
{
    private static Brush UnknownBrush => ThemeBrush.Get("Brush.Outline", 0xFF9CA3AF);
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
