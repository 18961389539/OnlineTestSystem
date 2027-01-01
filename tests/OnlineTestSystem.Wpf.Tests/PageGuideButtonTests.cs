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
    /// 页头“说明”入口是 40 高的图标 + 文字胶囊：触摸屏好点中，也不只靠悬停 Tooltip 才看得懂。
    /// 回归背景：曾被 DialogButton 的 MinWidth=96 撑成 96×30 的长条空框；后来改成纯图标按钮，
    /// 触屏没有 hover，入口含义不直观。
    /// </summary>
    [Fact]
    public Task PageGuideButton_RendersAsIconAndTextPill_WithReadableLabel()
        => ui.RunAsync(() =>
        {
            var guide = new PageGuideButton();
            var host = new StackPanel { Orientation = Orientation.Horizontal };
            host.Children.Add(guide);
            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();

            Assert.Equal(40, guide.ActualHeight);
            Assert.True(guide.ActualWidth > 48, $"图标+文字按钮宽度应大于纯图标尺寸，实际 {guide.ActualWidth}");

            var inner = FindVisualChild<Button>(guide);
            Assert.NotNull(inner);
            Assert.Equal(40, inner!.ActualHeight);
            Assert.Equal(40, inner.Height);
            Assert.Equal(0, inner.MinWidth);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(inner)));
            Assert.NotNull(inner.ToolTip);

            var panel = Assert.IsType<StackPanel>(inner.Content);
            var label = Assert.Single(panel.Children.OfType<TextBlock>());
            Assert.Equal(Application.Current!.FindResource("BtnPageGuide"), label.Text);
            Assert.False(string.IsNullOrWhiteSpace(label.Text));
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
