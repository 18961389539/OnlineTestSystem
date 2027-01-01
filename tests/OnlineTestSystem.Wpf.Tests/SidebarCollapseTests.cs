using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 侧边栏收起：标题栏按钮把左侧导航栏收为 0 宽，工作区拿回全部横向空间；
/// 再点一次恢复 82 宽。按钮位于自定义标题栏内，必须显式可命中（否则被拖动区域吞掉点击）。
/// </summary>
[Collection(WpfCollection.Name)]
public class SidebarCollapseTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task ToggleSidebar_CollapsesToZero_ExpandsBack_AndStaysClickableInTitleBar()
        => ui.RunAsync(async () =>
        {
            var (window, services) = CreateWindow();
            using (services)
            {
                try
                {
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, 1200, 800);

                    var workspace = Assert.IsType<Grid>(window.FindName("WorkspaceGrid"));
                    var navRail = Assert.IsType<Border>(window.FindName("NavRail"));
                    var navColumn = workspace.ColumnDefinitions[0];
                    var toggle = Assert.IsType<Button>(window.FindName("SidebarToggleButton"));
                    var host = Assert.IsType<Grid>(window.FindName("TestBenchHost"));

                    // 默认展开：82 宽导航 + 剩余给内容；切换按钮在标题栏内可点击（不被 Caption 拖动区吞掉）。
                    Assert.False(window.IsSidebarCollapsed);
                    Assert.Equal(82, navColumn.Width.Value);
                    Assert.Equal(Visibility.Visible, navRail.Visibility);
                    Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(toggle));
                    Assert.Equal(1118, host.ActualWidth, 3);
                    Assert.Equal(Loc.T("BtnCollapseSidebar", "Collapse sidebar"), ToolTipAssistant.GetTitle(toggle));

                    // 收起：导航列 0、整块隐藏，测试台拿回 82 宽；提示切换为展开。
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await LayoutAsync(content, 1200, 800);
                    await Application.Current!.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                    Assert.True(window.IsSidebarCollapsed);
                    Assert.Equal(0, navColumn.Width.Value);
                    Assert.Equal(Visibility.Collapsed, navRail.Visibility);
                    Assert.Equal(1200, host.ActualWidth, 3);
                    Assert.Equal(Loc.T("BtnExpandSidebar", "Expand sidebar"), ToolTipAssistant.GetTitle(toggle));
                    Assert.Equal(Loc.T("BtnExpandSidebar", "Expand sidebar"), AutomationProperties.GetName(toggle));

                    // 再展开：恢复原状，导航栏与提示回到初始状态。
                    toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await LayoutAsync(content, 1200, 800);

                    Assert.False(window.IsSidebarCollapsed);
                    Assert.Equal(82, navColumn.Width.Value);
                    Assert.Equal(Visibility.Visible, navRail.Visibility);
                    Assert.Equal(1118, host.ActualWidth, 3);
                    Assert.Equal(Loc.T("BtnCollapseSidebar", "Collapse sidebar"), ToolTipAssistant.GetTitle(toggle));
                }
                finally
                {
                    window.Close();
                }
            }
        });

    private static (MainWindow Window, ServiceProvider Services) CreateWindow()
    {
        var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
        var repo = new OnlineTestRepository(factory);
        var hw = new HardwareManager();
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var vm = new MainViewModel(repo, hw, engine);
        var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(vm, services);
        return (window, services);
    }

    private static async Task LayoutAsync(FrameworkElement content, double width, double height)
    {
        for (int i = 0; i < 3; i++)
        {
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            await Application.Current!.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
