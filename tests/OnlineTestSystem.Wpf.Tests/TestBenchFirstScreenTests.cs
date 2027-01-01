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
/// 100% 与 110% 界面缩放下，底部「总判定」四维状态和左侧主操作卡必须完整留在首屏，整页不滚动。
/// 中栏测量行由当前配方决定（默认模型为 7 行）；项数超出测量区时只允许测量区自身滚动。
/// 即使顶部出现横幅占用高度，判定条也不能被顶出首屏。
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
    public Task FirstScreen_ShowsRecipeMeasurementsVerdictAndActionCard_WithoutPageScroll(double uiScale)
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(uiScale, persist: false);
                var (window, vm, services) = CreateWindow();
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

                    // 默认模型（全开 + 全闭，默认判定项）共 7 行，由配方执行计划决定而不是固定 6 行。
                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    var rows = Descendants<MeasurementRow>(content).ToArray();
                    Assert.Equal(7, rows.Length);
                    Assert.Equal(vm.MeasurementItemCount, rows.Length);
                    Assert.Equal("7", Require<TextBlock>(window, "TxtMeasurementItemCount").Text);

                    // 首行必须在测量区视口内；若测量区发生内部纵向滚动，滚动到末尾后最后一行也必须完整可见。
                    var firstBounds = rows[0].TransformToAncestor(measurementScroll)
                        .TransformBounds(new Rect(rows[0].RenderSize));
                    Assert.True(firstBounds.Top >= -0.5 && firstBounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                        $"first row outside measurement viewport: top={firstBounds.Top:0.0}, bottom={firstBounds.Bottom:0.0}, " +
                        $"viewport={measurementScroll.ViewportHeight:0.0} (scale {uiScale})");
                    if (measurementScroll.ScrollableHeight > 0.5)
                    {
                        measurementScroll.ScrollToEnd();
                        content.UpdateLayout();
                        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    var lastBounds = rows[^1].TransformToAncestor(measurementScroll)
                        .TransformBounds(new Rect(rows[^1].RenderSize));
                    Assert.True(lastBounds.Top >= -0.5 && lastBounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                        $"last row outside measurement viewport: top={lastBounds.Top:0.0}, bottom={lastBounds.Bottom:0.0}, " +
                        $"viewport={measurementScroll.ViewportHeight:0.0} (scale {uiScale})");

                    // 主操作卡（含「开始测试」按钮）与左右栏底部关键内容也要在首屏内，防止三栏被裁。
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "OperatorActionCard"), "OperatorActionCard");
                    AssertFullyVisible(content, Require<Button>(window, "BtnStartTest"), "BtnStartTest");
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

    /// <summary>
    /// 现场电脑没有键盘鼠标：主操作卡必须给出可点击/触摸的「开始测试」按钮；
    /// 待机（监控未启动）或条码未录入时禁用，等待启动后可用，测试中隐藏。
    /// </summary>
    [Fact]
    public Task StartButton_IsShownAndEnabled_WhenWaitingStart_AndHiddenWhileTesting()
        => ui.RunAsync(async () =>
        {
            var (window, vm, services) = CreateWindow();
            using (services)
            {
                var content = (FrameworkElement)window.Content;
                var button = Require<Button>(window, "BtnStartTest");

                // 初始 Idle（监控尚未启动）：按钮可见但禁用，避免无效点击。
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.False(button.IsEnabled);

                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.WaitingStart,
                    LiveRevision = 1
                });
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);

                Assert.True(vm.ShowStartTestButton);
                Assert.True(vm.CanStartTest);
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.True(button.IsEnabled);
                Assert.NotNull(vm.StartTestCommand);

                // 启用条码后，未录入条码时禁用，录入后立即可用。
                vm.UseBarcode = true;
                Assert.False(vm.CanStartTest);
                vm.BarcodeInput = "SN-001";
                Assert.True(vm.CanStartTest);
                vm.UseBarcode = false;

                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.Sampling,
                    StepIndex = 1,
                    TotalSteps = 1,
                    LiveRevision = 2
                });
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);

                Assert.False(vm.ShowStartTestButton);
                Assert.False(vm.CanStartTest);
                Assert.Equal(Visibility.Collapsed, button.Visibility);
            }
        });

    /// <summary>
    /// 待机/等待启动且没有启动被拒原因时，主操作卡精简成只剩「开始测试」按钮（约 58px），
    /// 能否点击只由按钮使能状态表达，不再显示「可以开始测试」等状态文字；
    /// 标题/说明/进度收进按钮 ToolTip 与帮助文档；出现启动被拒原因或进入测试后恢复完整卡片，
    /// 动态信息不能被精简模式藏掉。
    /// </summary>
    [Fact]
    public Task OperatorActionCard_CompactsToButtonOnly_WhenReadyToStart()
        => ui.RunAsync(async () =>
        {
            var (window, vm, services) = CreateWindow();
            using (services)
            {
                var content = (FrameworkElement)window.Content;
                var card = Require<FrameworkElement>(window, "OperatorActionCard");
                var stateRow = Require<FrameworkElement>(window, "OperatorActionStateRow");
                var title = Require<TextBlock>(window, "TxtOperatorActionTitle");
                var detail = Require<TextBlock>(window, "TxtOperatorActionDetail");
                var progress = Require<TextBlock>(window, "TxtOperatorActionProgress");
                var button = Require<Button>(window, "BtnStartTest");

                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.WaitingStart,
                    LiveRevision = 1
                });
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);

                Assert.True(vm.IsOperatorActionCompact);
                Assert.Equal(Visibility.Collapsed, stateRow.Visibility);
                Assert.Equal(Visibility.Collapsed, title.Visibility);
                Assert.Equal(Visibility.Collapsed, detail.Visibility);
                Assert.Equal(Visibility.Collapsed, progress.Visibility);
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.True(button.IsEnabled);
                Assert.True(card.ActualHeight <= 80,
                    $"精简后的主操作卡应约 58px 高，实际 {card.ActualHeight:0.0}");
                double compactHeight = card.ActualHeight;

                // 不可开测时仍保持精简，只用按钮禁用表达不可点击，不再追加文字提示。
                vm.UseBarcode = true;
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);
                Assert.True(vm.IsOperatorActionCompact);
                Assert.Equal(Visibility.Collapsed, stateRow.Visibility);
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.False(button.IsEnabled);
                vm.UseBarcode = false;

                // 启动被拒（动态原因）必须完整显示，不能只在 ToolTip 里。
                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.WaitingStart,
                    StartBlockReason = "Barcode does not match the current recipe rule",
                    StartBlockReasonCode = "BARCODE_RULE",
                    LiveRevision = 2
                });
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);
                Assert.False(vm.IsOperatorActionCompact);
                Assert.Equal(Visibility.Visible, stateRow.Visibility);
                Assert.Equal(Visibility.Visible, title.Visibility);
                Assert.Equal(Visibility.Visible, detail.Visibility);
                Assert.Equal(Visibility.Visible, progress.Visibility);
                Assert.Contains("Barcode does not match", detail.Text);
                Assert.True(card.ActualHeight > compactHeight,
                    $"被拒原因恢复完整卡片后应更高：{card.ActualHeight:0.0} vs {compactHeight:0.0}");

                // 测试中同样保持完整卡片（步骤标题/剩余时间不能藏）。
                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.Sampling,
                    StepIndex = 1,
                    TotalSteps = 1,
                    LiveRevision = 3
                });
                await LayoutAsync(content, WorkAreaWidth, WorkAreaHeight);
                Assert.False(vm.IsOperatorActionCompact);
                Assert.Equal(Visibility.Visible, stateRow.Visibility);
                Assert.Equal(Visibility.Visible, title.Visibility);
                Assert.Equal(Visibility.Visible, detail.Visibility);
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
