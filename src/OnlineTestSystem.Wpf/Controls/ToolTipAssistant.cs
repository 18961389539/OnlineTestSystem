using System.Windows;
using System.Windows.Controls;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 统一 Tooltip 附加属性：控件只需提供标题与说明，样式由全局 ToolTip 样式负责。
/// 禁用控件同样显示提示（用于说明不可用原因），语言切换时 DynamicResource 更新并重建内容。
/// </summary>
public static class ToolTipAssistant
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.RegisterAttached(
        "Title", typeof(string), typeof(ToolTipAssistant), new PropertyMetadata(null, OnTipChanged));

    public static readonly DependencyProperty DetailProperty = DependencyProperty.RegisterAttached(
        "Detail", typeof(string), typeof(ToolTipAssistant), new PropertyMetadata(null, OnTipChanged));

    public static string? GetTitle(DependencyObject obj) => (string?)obj.GetValue(TitleProperty);

    public static void SetTitle(DependencyObject obj, string? value) => obj.SetValue(TitleProperty, value);

    public static string? GetDetail(DependencyObject obj) => (string?)obj.GetValue(DetailProperty);

    public static void SetDetail(DependencyObject obj, string? value) => obj.SetValue(DetailProperty, value);

    private static void OnTipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        string? title = GetTitle(element);
        string? detail = GetDetail(element);
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(detail))
        {
            element.ClearValue(FrameworkElement.ToolTipProperty);
            return;
        }

        var panel = new StackPanel { MaxWidth = 340 };

        if (!string.IsNullOrWhiteSpace(title))
        {
            var titleBlock = new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            panel.Children.Add(titleBlock);
        }

        if (!string.IsNullOrWhiteSpace(detail))
        {
            var detailBlock = new TextBlock
            {
                Text = detail,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, string.IsNullOrWhiteSpace(title) ? 0 : 4, 0, 0)
            };
            detailBlock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
            detailBlock.SetResourceReference(TextBlock.FontSizeProperty, "FontSize.CaptionSmall");
            panel.Children.Add(detailBlock);
        }

        ToolTipService.SetShowOnDisabled(element, true);
        element.ToolTip = new ToolTip { Content = panel };
    }
}
