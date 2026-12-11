using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OnlineTestSystem.Wpf.Converters;

/// <summary>
/// 左侧配方列表的列宽：展开 300px，折叠 40px。
/// 工控小屏或高 DPI 下把列表收起，给分步限值表让出横向空间。
/// </summary>
public sealed class RecipeListWidthConverter : IValueConverter
{
    public double ExpandedWidth { get; set; } = 300;

    public double CollapsedWidth { get; set; } = 40;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => new GridLength(value is true ? CollapsedWidth : ExpandedWidth);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
