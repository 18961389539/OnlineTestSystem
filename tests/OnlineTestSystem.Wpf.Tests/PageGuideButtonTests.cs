using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Controls;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class PageGuideButtonTests(WpfDispatcherFixture ui)
{
    /// <summary>
    /// 页头「i」说明按钮必须是紧凑圆形图标按钮（触摸屏放大到 40×40，未被 DialogButton 的 MinWidth=96 拉成长条）。
    /// 回归背景：曾套用 DialogButton（MinWidth=96），实际渲染成 96×30 的长条空框，
    /// 在每页页头都像输入框/占位符。
    /// </summary>
    [Fact]
    public Task PageGuideButton_RendersAsCompactIconButton_NotStretchedByDialogButtonMinWidth()
        => ui.RunAsync(() =>
        {
            var guide = new PageGuideButton();
            var host = new StackPanel { Orientation = Orientation.Horizontal };
            host.Children.Add(guide);
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();

            Assert.Equal(40, guide.ActualWidth);
            Assert.Equal(40, guide.ActualHeight);

            var inner = FindVisualChild<Button>(guide);
            Assert.NotNull(inner);
            Assert.Equal(40, inner!.ActualWidth);
            Assert.Equal(40, inner.ActualHeight);
            Assert.Equal(40, inner.Width);
            Assert.Equal(40, inner.Height);
            Assert.Equal(0, inner.MinWidth);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(inner)));
            Assert.NotNull(inner.ToolTip);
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
}
