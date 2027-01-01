using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 触摸滚动：ScrollViewer 默认 PanningMode=None，没有鼠标滚轮的触摸屏上必须显式打开平移。
/// </summary>
[Collection(WpfCollection.Name)]
public class TouchScrollingTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Apply_MapsPanningModeFromScrollDirections() => ui.RunAsync(() =>
    {
        var vertical = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        TouchScrolling.Apply(vertical);
        Assert.Equal(PanningMode.VerticalOnly, vertical.PanningMode);

        var both = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        TouchScrolling.Apply(both);
        Assert.Equal(PanningMode.Both, both.PanningMode);

        var horizontal = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        TouchScrolling.Apply(horizontal);
        Assert.Equal(PanningMode.HorizontalOnly, horizontal.PanningMode);

        var none = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        none.PanningMode = PanningMode.Both; // 先故意设错，确认 Apply 会改回 None
        TouchScrolling.Apply(none);
        Assert.Equal(PanningMode.None, none.PanningMode);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Apply_SkipsTextBoxInternalScrollHost() => ui.RunAsync(() =>
    {
        // 测试环境不加载 HandyControl 模板：给 TextBox 换一个最小模板，保证内部 ScrollViewer 的 TemplatedParent 是 TextBox。
        var textBox = new TextBox { Text = "abc", Width = 200, Height = 36 };
        var factory = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        textBox.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = factory };
        textBox.ApplyTemplate();

        var host = (ScrollViewer?)textBox.Template.FindName("PART_ContentHost", textBox);
        Assert.NotNull(host);
        Assert.Same(textBox, host!.TemplatedParent);

        TouchScrolling.Apply(host);
        Assert.Equal(PanningMode.None, host.PanningMode);
        return Task.CompletedTask;
    });
}
