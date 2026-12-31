using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 主测试台首屏验收（P0-5）：在 1920×1080 @125% 的工作区 1536×824 DIP 内（最大化时再减 7 DIP 外圈边距），
/// 100% 与 110% 界面缩放下，6 项测量、底部「总判定」四维状态和左侧主操作卡必须全部在首屏完整可见，
/// 不依赖整页滚动；即使顶部出现横幅占用高度，判定条也不能被顶出首屏。
/// </summary>
[Collection(WpfCollection.Name)]
public class TestBenchFirstScreenTests(WpfDispatcherFixture ui)
{
    private const double WorkAreaWidth = 1536;
    private const double WorkAreaHeight = 824;
    private const double MaxWindowChromeMargin = 7;

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.1)]
    public Task FirstScreen_ShowsSixMeasurementsVerdictAndActionCard_WithoutPageScroll(double uiScale)
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(uiScale, persist: false);
                var (window, _, services) = CreateWindow();
                using (services)
                {
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                        WorkAreaHeight - MaxWindowChromeMargin * 2);

                    // 整页不再可滚动：外层 ScrollViewer 禁用纵向滚动，三栏只使用分配给它们的有限高度。
                    var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                    Assert.Equal(ScrollBarVisibility.Disabled, pageScroll.VerticalScrollBarVisibility);
                    Assert.True(pageScroll.ScrollableHeight <= 0.5,
                        $"page must not scroll, scrollable={pageScroll.ScrollableHeight:0.0}");

                    // 判定条（含四维状态标签）固定在首屏底部，完整可见。
                    var verdict = Require<FrameworkElement>(window, "VerdictBar");
                    AssertFullyVisible(content, verdict, "VerdictBar");
                    var verdictText = Require<FrameworkElement>(window, "TxtOverallVerdict");
                    AssertFullyVisible(content, verdictText, "TxtOverallVerdict");
                    foreach (string name in new[] { "TxtDimMeasurement", "TxtDimValidity", "TxtDimSave", "TxtDimRelease" })
                        AssertFullyVisible(content, Require<FrameworkElement>(window, name), name);

                    // 6 项测量行都在测量区视口内，且测量区不需要内部纵向滚动。
                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    var rows = Descendants<MeasurementRow>(content).ToArray();
                    Assert.Equal(6, rows.Length);
                    foreach (var row in rows)
                    {
                        var bounds = row.TransformToAncestor(measurementScroll)
                            .TransformBounds(new Rect(row.RenderSize));
                        Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                            $"{row.Label} outside measurement viewport: top={bounds.Top:0.0}, bottom={bounds.Bottom:0.0}, " +
                            $"viewport={measurementScroll.ViewportHeight:0.0} (scale {uiScale})");
                    }
                    Assert.True(measurementScroll.ScrollableHeight <= 0.5,
                        $"measurements must fit without scroll at scale {uiScale}, scrollable={measurementScroll.ScrollableHeight:0.0}");

                    // 主操作卡（「按 F9 开始测试」）与左右栏底部关键内容也要在首屏内，防止三栏被裁。
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "OperatorActionCard"), "OperatorActionCard");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "BtnResetStats"), "BtnResetStats");
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    [Fact]
    public Task FirstScreen_VerdictAndActionStayVisible_WhenBannerConsumesHeight()
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(1.1, persist: false);
                var (window, vm, services) = CreateWindow();
                using (services)
                {
                    vm.IsOnboardingVisible = true;
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                        WorkAreaHeight - MaxWindowChromeMargin * 2);

                    // 横幅占高后测量区/步骤轨允许在栏内滚动，但「总判定」和主操作卡不能被顶出首屏，
                    // 也不能退回整页滚动。
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "OperatorActionCard"), "OperatorActionCard");
                    var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                    Assert.True(pageScroll.ScrollableHeight <= 0.5,
                        $"page must not scroll with banner, scrollable={pageScroll.ScrollableHeight:0.0}");
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    /// <summary>
    /// 判定项 NG 停机待确认：动作卡多出「继续剩余步骤 / 结束判 NG」两个按钮后，
    /// 在目标工作区 1536×824 @110% 下仍必须与总判定条一起完整留在首屏内，不能把步骤轨或按钮裁掉。
    /// </summary>
    [Fact]
    public Task NgHold_ShowsBothConfirmActions_OnFirstScreen_AtTargetWorkArea()
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(1.1, persist: false);
                var (window, vm, services) = CreateWindow();
                using (services)
                {
                    vm.OnSnapshotUpdated(new TestSnapshot
                    {
                        Phase = TestPhase.WaitingNgConfirm,
                        OverallStatus = JudgementStatus.Ng,
                        StepIndex = 1,
                        TotalSteps = 2,
                        StepProgress = 1,
                        CanContinueAfterNgHold = true,
                        StepJudgements =
                        [
                            new(TestSteps.Open, JudgeItemKeys.Flow, 1, 10, 20, JudgementStatus.Ng)
                        ],
                        StepMessage = Loc.T("StepNgHold", "NG detected - test stopped, waiting for manual confirmation"),
                        LiveRevision = 1
                    });

                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                        WorkAreaHeight - MaxWindowChromeMargin * 2);
                    await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                    Assert.True(vm.IsNgHoldPending);
                    Assert.True(vm.CanContinueAfterNgHold);
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "OperatorActionCard"), "OperatorActionCard");

                    var btnContinue = Require<Button>(window, "BtnNgContinue");
                    var btnEnd = Require<Button>(window, "BtnNgEndAsNg");
                    Assert.Equal(Visibility.Visible, btnContinue.Visibility);
                    Assert.Equal(Visibility.Visible, btnEnd.Visibility);
                    Assert.True(btnContinue.IsEnabled);
                    AssertFullyVisible(content, btnContinue, "BtnNgContinue");
                    AssertFullyVisible(content, btnEnd, "BtnNgEndAsNg");

                    var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                    Assert.True(pageScroll.ScrollableHeight <= 0.5,
                        $"page must not scroll in NG hold, scrollable={pageScroll.ScrollableHeight:0.0}");
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    private static (MainWindow Window, MainViewModel Vm, ServiceProvider Services) CreateWindow()
    {
        var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
        var hw = new HardwareManager();
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine);
        var services = new ServiceCollection().BuildServiceProvider();
        var window = new MainWindow(vm, services);
        return (window, vm, services);
    }

    private static async Task LayoutAsync(FrameworkElement content, double width, double height)
    {
        for (int i = 0; i < 3; i++)
        {
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static T Require<T>(FrameworkElement window, string name) where T : FrameworkElement
        => Assert.IsAssignableFrom<T>(window.FindName(name));

    private static void AssertFullyVisible(FrameworkElement viewport, FrameworkElement element, string what)
    {
        // 离屏排版不建 PresentationSource，IsVisible 恒为 false；以 Visibility 与实际尺寸判断。
        Assert.True(element.Visibility == Visibility.Visible, $"{what} is not visible (Visibility={element.Visibility})");
        Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0,
            $"{what} has zero size: {element.ActualWidth:0.0}x{element.ActualHeight:0.0}");
        var bounds = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
        Assert.True(bounds.Left >= -0.5, $"{what} clipped at left: left={bounds.Left:0.0}");
        Assert.True(bounds.Top >= -0.5, $"{what} clipped at top: top={bounds.Top:0.0}");
        Assert.True(bounds.Right <= viewport.ActualWidth + 0.5,
            $"{what} clipped at right: right={bounds.Right:0.0}, viewport={viewport.ActualWidth:0.0}");
        Assert.True(bounds.Bottom <= viewport.ActualHeight + 0.5,
            $"{what} clipped at bottom: bottom={bounds.Bottom:0.0}, viewport={viewport.ActualHeight:0.0}");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
