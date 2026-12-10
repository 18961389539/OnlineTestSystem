using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using OnlineTestSystem.Wpf.Controls;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 分区高亮的可用性契约：「前往修复」点下去必须真的闪起来。
/// <para>
/// 这类问题不会编译报错——键写错、分区被折叠、AdornerLayer 取不到，
/// 全都表现为"点了没反应"。所以这里用真实 Window 承载元素，
/// 断言 <see cref="SectionHighlighter.Focus"/> 的返回值和 adorner 是否挂上。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class SectionHighlighterTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task Focus_KnownVisibleSection_AddsAdorner() => ui.RunAsync(async () =>
    {
        var host = new Border { Width = 160, Height = 80 };
        SectionHighlighter.SetKey(host, "Test.Section");

        var window = CreateHostWindow(host);
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Loaded);

            Assert.True(SectionHighlighter.Focus("Test.Section"));

            var layer = AdornerLayer.GetAdornerLayer(host);
            Assert.NotNull(layer);
            Assert.NotEmpty(layer.GetAdorners(host) ?? Array.Empty<Adorner>());
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("Test.NotRegistered")]
    [InlineData("")]
    [InlineData(null)]
    public Task Focus_UnknownOrEmptyKey_ReturnsFalse(string? key) => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        Assert.False(SectionHighlighter.Focus(key));
    });

    [Fact]
    public Task Focus_CollapsedSection_ReturnsFalse() => ui.RunAsync(async () =>
    {
        // 分区被折叠时闪一个看不见的框，比不闪更让人困惑：必须明确返回 false。
        var host = new Border { Width = 160, Height = 80, Visibility = Visibility.Collapsed };
        SectionHighlighter.SetKey(host, "Test.Collapsed");

        var window = CreateHostWindow(host);
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Assert.False(SectionHighlighter.Focus("Test.Collapsed"));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task UnloadedSection_IsDeregistered() => ui.RunAsync(async () =>
    {
        // 页面重建后旧实例必须注销，否则 Focus 会打到一个已经不在树上的元素上。
        var host = new Border { Width = 160, Height = 80 };
        SectionHighlighter.SetKey(host, "Test.Unload");

        var window = CreateHostWindow(host);
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        Assert.True(SectionHighlighter.Focus("Test.Unload"));

        window.Close();
        await Dispatcher.Yield(DispatcherPriority.Loaded);

        Assert.False(SectionHighlighter.Focus("Test.Unload"));
        SectionHighlighter.ResetForTests();
    });

    private static Window CreateHostWindow(UIElement content) => new()
    {
        Content = content,
        Width = 320,
        Height = 240,
        WindowStyle = WindowStyle.None,
        ShowInTaskbar = false,
        ShowActivated = false
    };
}
