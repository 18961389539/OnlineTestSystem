using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OnlineTestSystem.Wpf.Controls;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class PageGuideButtonTests(WpfDispatcherFixture ui)
{
    /// <summary>
    /// 页头“本页说明”入口是 40×40 的灯泡图标圆钮：触摸屏好点中，含义由 Tooltip / 无障碍名称承担。
    /// 不再放「说明」文字：文字既像字段标签，也和顶栏「帮助」的 i 图标语义重复。
    /// 回归背景：曾被 DialogButton 的 MinWidth=96 撑成 96×30 的长条空框。
    /// </summary>
    [Fact]
    public Task PageGuideButton_RendersAsLightbulbIconButton_WithAccessibleName()
        => ui.RunAsync(() =>
        {
            var guide = new PageGuideButton();
            var host = new StackPanel { Orientation = Orientation.Horizontal };
            host.Children.Add(guide);
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();

            Assert.Equal(40, guide.ActualHeight);
            Assert.Equal(40, guide.ActualWidth);

            var inner = FindVisualChild<Button>(guide);
            Assert.NotNull(inner);
            Assert.Equal(40, inner!.ActualHeight);
            Assert.Equal(40, inner.Width);
            Assert.Equal(0, inner.MinWidth);
            Assert.Equal(Application.Current!.FindResource("LblPageGuideTitle"), AutomationProperties.GetName(inner));
            Assert.NotNull(inner.ToolTip);

            var icon = Assert.IsType<Path>(inner.Content);
            Assert.Same(Application.Current!.FindResource("Icon.Lightbulb"), icon.Data);
            Assert.Empty(FindVisualChildren<TextBlock>(guide));
            return Task.CompletedTask;
        });

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }
}
