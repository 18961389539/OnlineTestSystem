using System.Windows;
using System.Windows.Controls;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class PageGuideWindowTests(WpfDispatcherFixture ui)
{
    /// <summary>
    /// 说明窗口：标题带当前页名、正文区自适应剩余高度（不再固定 BodyMaxHeight=480）、
    /// 无手册页时隐藏“打开完整手册”入口。
    /// </summary>
    [Fact]
    public Task PageGuideWindow_ShowsPageTitle_AdaptsToHeight_AndTogglesManualButton()
        => ui.RunAsync(() =>
        {
            var resources = new ResourceDictionary
            {
                Source = new Uri("/OnlineTestSystem.Wpf;component/Resources/Strings.zh-CN.xaml", UriKind.Relative)
            };
            string body = (string)resources["HelpTestBenchBody"];

            var window = new PageGuideWindow();
            window.Apply(body, 0, "主测试台");

            Assert.Contains("主测试台", window.Title);
            Assert.Contains("本页说明", window.Title);
            Assert.Equal(window.Title, window.HeaderTitleText.Text);
            Assert.Equal(Visibility.Visible, window.ManualButton.Visibility);
            Assert.Equal(Visibility.Visible, window.ManualSeparator.Visibility);

            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(796, 560));
            content.Arrange(new Rect(0, 0, 796, 560));
            content.UpdateLayout();

            Assert.True(double.IsPositiveInfinity(window.Guide.BodyScroll.MaxHeight));
            Assert.True(window.Guide.BodyScroll.ActualHeight > 250,
                $"正文滚动区应自适应剩余高度，实际 {window.Guide.BodyScroll.ActualHeight}");
            Assert.NotEmpty(window.Guide.SectionChips.Children);

            window.Apply(body, -1, "主测试台");
            Assert.Equal(Visibility.Collapsed, window.ManualButton.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ManualSeparator.Visibility);
            return Task.CompletedTask;
        });
}
