using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 始终可见滚动条：HandyControl 默认滚动条未悬停时 Opacity=0，宽表/长列表的滑块在触摸屏和鼠标下都不可见。
/// 这里验证应用级样式与 DataGrid 内部滚动条的替换逻辑：换用统一模板并显式恢复不透明度。
/// </summary>
[Collection(WpfCollection.Name)]
public class ScrollBarAssistantTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Apply_MakesDataGridScrollBarsUseVisibleStyle_WithFullOpacity() => ui.RunAsync(() =>
    {
        var grid = new DataGrid
        {
            Width = 320,
            Height = 220,
            ItemsSource = Enumerable.Range(0, 80).Select(i => new { Index = i, Text = $"row-{i:000}" }).ToList(),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var host = new Border { Child = grid, Width = 320, Height = 220 };
        host.Measure(new Size(320, 220));
        host.Arrange(new Rect(0, 0, 320, 220));
        host.UpdateLayout();

        ScrollBarAssistant.Apply(host);
        grid.UpdateLayout();
        host.UpdateLayout();

        var bars = VisualDescendants(host).OfType<ScrollBar>()
            .Where(b => b.Visibility == Visibility.Visible)
            .ToList();
        Assert.Contains(bars, b => b.Orientation == Orientation.Vertical);
        var style = Assert.IsType<Style>(Application.Current!.TryFindResource("ScrollBar.Visible"));
        Assert.All(bars, bar =>
        {
            Assert.Same(style, bar.Style);
            Assert.Equal(1d, bar.Opacity);
            Assert.True(bar.ActualWidth > 0 && bar.ActualHeight > 0);
        });
        return Task.CompletedTask;
    });

    [Fact]
    public Task VisibleStyle_ReadsThumbBrushes_FromBothThemes() => ui.RunAsync(() =>
    {
        // 浅色 Theme.xaml 与深色 Theme.Dark.xaml 必须成对提供滑块色，否则换肤后滑块会失去对比度。
        var theme = new ResourceDictionary
        {
            Source = new Uri("/OnlineTestSystem.Wpf;component/Resources/Theme.xaml", UriKind.Relative)
        };
        var dark = new ResourceDictionary
        {
            Source = new Uri("/OnlineTestSystem.Wpf;component/Resources/Theme.Dark.xaml", UriKind.Relative)
        };
        Assert.IsType<Style>(theme["ScrollBar.Visible"]);
        Assert.NotNull(theme["Brush.ScrollThumb"]);
        Assert.NotNull(theme["Brush.ScrollThumbHover"]);
        Assert.NotNull(dark["Brush.ScrollThumb"]);
        Assert.NotNull(dark["Brush.ScrollThumbHover"]);
        return Task.CompletedTask;
    });

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in VisualDescendants(child))
                yield return descendant;
        }
    }
}
