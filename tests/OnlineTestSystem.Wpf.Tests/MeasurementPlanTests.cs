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
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 中栏测量区由当前配方驱动：只显示配方实际判定的「步骤 × 指标」，超过六项时在测量区内部滚动，
/// 仅测量模式回退显示默认测量项并明确标注；总判定条仍固定在中栏底部，整页不滚动。
/// </summary>
[Collection(WpfCollection.Name)]
public class MeasurementPlanTests(WpfDispatcherFixture ui)
{
    private const double WorkAreaWidth = 1536;
    private const double WorkAreaHeight = 824;
    private const double MaxWindowChromeMargin = 7;

    [Fact]
    public Task TwoItemRecipe_ShowsOnlyThoseTwoJudgedItems_AndUpdatesFromSnapshot()
        => ui.RunAsync(async () =>
        {
            var model = new VacuumModelSetting
            {
                ModelName = "TWO-ITEMS",
                EnableOpenTest = true,
                EnableEta1Test = false,
                EnableEta2Test = false,
                EnableEta3Test = false,
                EnableVacTest = false,
                QLo = 10,
                QHi = 150,
                OpenPowerLo = 100,
                OpenPowerHi = 800,
                FlowUnit = FlowUnit.LiterPerSecond
            };
            model.EnsureStepLimits();
            // 逆序填写：计划与界面仍按全局规范顺序（Power → Current → Flow → Vacuum …）输出
            model.GetStepLimit(TestSteps.Open).JudgedItems =
                $"{JudgeItemKeys.Flow},{JudgeItemKeys.Power}";

            var (window, vm, services) = CreateWindow(model);
            using (services)
            {
                var content = (FrameworkElement)window.Content;
                await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                    WorkAreaHeight - MaxWindowChromeMargin * 2);

                Assert.Equal(2, vm.MeasurementItemCount);
                var group = Assert.Single(vm.MeasurementGroups);
                Assert.Equal(TestSteps.Open, group.Step);
                Assert.Equal(new[] { JudgeItemKeys.Power, JudgeItemKeys.Flow },
                    group.Items.Select(x => x.ItemKey).ToArray());

                var power = group.Items[0];
                Assert.Equal(Loc.T("LblItemPower", "Power"), power.Label);
                Assert.Equal("W", power.Unit);
                Assert.Equal("800", power.Upper);
                Assert.Equal("100", power.Lower);
                var flow = group.Items[1];
                Assert.Equal(Loc.T("LblItemFlow", "Air flow"), flow.Label);
                Assert.Equal("L/s", flow.Unit);
                Assert.Equal("150", flow.Upper);
                Assert.Equal("10", flow.Lower);

                var rows = Descendants<MeasurementRow>(content).ToArray();
                Assert.Equal(2, rows.Length);
                Assert.Equal("2", Require<TextBlock>(window, "TxtMeasurementItemCount").Text);

                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    StepJudgements =
                    [
                        new(TestSteps.Open, JudgeItemKeys.Power, 690, 100, 800, JudgementStatus.Ok),
                        new(TestSteps.Open, JudgeItemKeys.Flow, 23.45, 10, 150, JudgementStatus.Ng)
                    ]
                });
                await FlushUiAsync();
                content.UpdateLayout();

                Assert.Equal("690.00", power.Value.DisplayValue);
                Assert.Equal(JudgementStatus.Ok, power.Value.Status);
                Assert.Equal("23.45", flow.Value.DisplayValue);
                Assert.Equal(JudgementStatus.Ng, flow.Value.Status);

                var flowRow = rows.Single(r => r.Label == Loc.T("LblItemFlow", "Air flow"));
                Assert.Equal("23.45", flowRow.Value.DisplayValue);
                Assert.Equal(JudgementStatus.Ng, flowRow.Value.Status);

                // 判定条仍固定在底部；两行不需要滚动，整页不滚动。
                var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                Assert.True(measurementScroll.ScrollableHeight <= 0.5,
                    $"two rows should fit without scroll, scrollable={measurementScroll.ScrollableHeight:0.0}");
                AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                Assert.True(pageScroll.ScrollableHeight <= 0.5,
                    $"page must not scroll, scrollable={pageScroll.ScrollableHeight:0.0}");
            }
        });

    [Fact]
    public Task RecipeWithMoreThanSixJudgedItems_ShowsAllRows_AndScrollsInsideMeasurementArea()
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(1.0, persist: false);
                var model = new VacuumModelSetting
                {
                    ModelName = "ALL-STEPS",
                    EnableOpenTest = true,
                    EnableEta1Test = true,
                    EnableEta2Test = true,
                    EnableEta3Test = true,
                    EnableVacTest = true
                };
                model.EnsureStepLimits();
                // 默认判定项：全开 4 + 效率×3 各 6 + 全闭 3 = 25 项，超过旧的固定六行。
                Assert.Equal(25, TestPlan.Build(model).Steps.Sum(s => s.JudgeItems.Count));

                var (window, vm, services) = CreateWindow(model);
                using (services)
                {
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                        WorkAreaHeight - MaxWindowChromeMargin * 2);

                    Assert.Equal(25, vm.MeasurementItemCount);
                    Assert.Equal(5, vm.MeasurementGroups.Count);
                    Assert.Equal("25", Require<TextBlock>(window, "TxtMeasurementItemCount").Text);

                    var rows = Descendants<MeasurementRow>(content).ToArray();
                    Assert.Equal(25, rows.Length);

                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    Assert.True(measurementScroll.ScrollableHeight > 0.5,
                        "25 rows must scroll inside the measurement area");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                    var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                    Assert.True(pageScroll.ScrollableHeight <= 0.5,
                        $"page must not scroll with 25 rows, scrollable={pageScroll.ScrollableHeight:0.0}");

                    // 滚动到末尾后最后一行必须可达，判定条仍然固定可见。
                    measurementScroll.ScrollToEnd();
                    content.UpdateLayout();
                    await FlushUiAsync();
                    var lastBounds = rows[^1].TransformToAncestor(measurementScroll)
                        .TransformBounds(new Rect(rows[^1].RenderSize));
                    Assert.True(lastBounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                        $"last row not reachable by scrolling: bottom={lastBounds.Bottom:0.0}, " +
                        $"viewport={measurementScroll.ViewportHeight:0.0}");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    [Fact]
    public Task MeasurementOnlyRecipe_ShowsDefaultMeasuredItems_WithMeasuredValuesAndBadge()
        => ui.RunAsync(async () =>
        {
            var model = new VacuumModelSetting
            {
                ModelName = "MEASURE-ONLY",
                EnableOpenTest = true,
                EnableVacTest = false,
                MeasurementOnlyMode = true
            };
            model.EnsureStepLimits();

            var (window, vm, services) = CreateWindow(model);
            using (services)
            {
                var content = (FrameworkElement)window.Content;
                await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                    WorkAreaHeight - MaxWindowChromeMargin * 2);

                Assert.True(vm.IsMeasurementOnlyView);
                Assert.Equal(TestSteps.DefaultItems(TestSteps.Open).Count, vm.MeasurementItemCount);
                var group = Assert.Single(vm.MeasurementGroups);
                Assert.Equal(TestSteps.DefaultItems(TestSteps.Open),
                    group.Items.Select(x => x.ItemKey).ToArray());

                // 「仅测量」徽标可见
                var badge = Assert.Single(Descendants<TextBlock>(content)
                    .Where(t => t.Text == Loc.T("TxtVerdictMeasurementOnly", "MEASUREMENT ONLY")
                                && t.Visibility == Visibility.Visible));
                Assert.True(badge.ActualWidth > 0);

                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    StepMeasurements =
                    [
                        new(TestSteps.Open, JudgeItemKeys.Power, 600),
                        new(TestSteps.Open, JudgeItemKeys.Current, 3.2),
                        new(TestSteps.Open, JudgeItemKeys.Flow, 12.5),
                        new(TestSteps.Open, JudgeItemKeys.Vacuum, 0.6)
                    ]
                });
                await FlushUiAsync();

                var flow = group.Items.Single(x => x.ItemKey == JudgeItemKeys.Flow);
                Assert.Equal("12.50", flow.Value.DisplayValue);
                Assert.Equal(12.5, flow.Value.RawValue);
                // 仅测量不判定：数值显示为未判定配色，不给 OK/NG。
                Assert.Equal(JudgementStatus.NotTested, flow.Value.Status);
                Assert.Equal("600.00", group.Items.Single(x => x.ItemKey == JudgeItemKeys.Power).Value.DisplayValue);
                Assert.Equal("0.60", group.Items.Single(x => x.ItemKey == JudgeItemKeys.Vacuum).Value.DisplayValue);
            }
        });

    [Fact]
    public Task RecipeWithAllJudgedItemsDisabled_FallsBackToMeasurementOnlyView()
        => ui.RunAsync(async () =>
        {
            var model = new VacuumModelSetting
            {
                ModelName = "NO-JUDGE",
                EnableOpenTest = true,
                EnableVacTest = false,
                MeasurementOnlyMode = false
            };
            model.EnsureStepLimits();
            model.GetStepLimit(TestSteps.Open).JudgedItems = TestSteps.None;

            var (_, vm, services) = CreateWindow(model);
            using (services)
            {
                await Task.CompletedTask;
                Assert.True(vm.IsMeasurementOnlyView);
                var group = Assert.Single(vm.MeasurementGroups);
                Assert.Equal(TestSteps.DefaultItems(TestSteps.Open),
                    group.Items.Select(x => x.ItemKey).ToArray());
            }
        });

    [Fact]
    public Task RecipeSwitch_RebuildsRows_AndDropsStaleValuesForOtherItems()
        => ui.RunAsync(async () =>
        {
            var modelA = new VacuumModelSetting
            {
                ModelName = "MODEL-A",
                EnableOpenTest = true,
                EnableVacTest = false,
                FlowUnit = FlowUnit.LiterPerSecond
            };
            modelA.EnsureStepLimits();
            modelA.GetStepLimit(TestSteps.Open).JudgedItems =
                $"{JudgeItemKeys.Flow},{JudgeItemKeys.Power}";
            modelA.GetStepLimit(TestSteps.Open).QHi = 150;

            var (_, vm, services) = CreateWindow(modelA);
            using (services)
            {
                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    StepJudgements =
                    [
                        new(TestSteps.Open, JudgeItemKeys.Flow, 23.45, 10, 150, JudgementStatus.Ng)
                    ]
                });
                await FlushUiAsync();
                var flowA = vm.MeasurementGroups.Single().Items.Single(x => x.ItemKey == JudgeItemKeys.Flow);
                Assert.Equal("23.45", flowA.Value.DisplayValue);
                Assert.Equal("150", flowA.Upper);

                // 换到只判电流的配方：行集合、限值、单位全部重建，旧的风量值不能残留到新行上。
                var modelB = new VacuumModelSetting
                {
                    ModelName = "MODEL-B",
                    EnableOpenTest = true,
                    EnableVacTest = false,
                    FlowUnit = FlowUnit.CubicMeterPerMinute
                };
                modelB.EnsureStepLimits();
                modelB.GetStepLimit(TestSteps.Open).JudgedItems = JudgeItemKeys.Current;
                modelB.GetStepLimit(TestSteps.Open).CurLo = 1;
                modelB.GetStepLimit(TestSteps.Open).CurHi = 10;
                vm.LoadModelForDisplay(modelB);

                Assert.Equal(1, vm.MeasurementItemCount);
                var current = Assert.Single(Assert.Single(vm.MeasurementGroups).Items);
                Assert.Equal(JudgeItemKeys.Current, current.ItemKey);
                Assert.Equal("A", current.Unit);
                Assert.Equal("1", current.Lower);
                Assert.Equal("10", current.Upper);
                Assert.Equal("—", current.Value.DisplayValue);
                Assert.Equal(JudgementStatus.NotTested, current.Value.Status);

                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    StepJudgements =
                    [
                        new(TestSteps.Open, JudgeItemKeys.Current, 3.5, 1, 10, JudgementStatus.Ok)
                    ]
                });
                await FlushUiAsync();
                Assert.Equal("3.50", current.Value.DisplayValue);
                Assert.Equal(JudgementStatus.Ok, current.Value.Status);
            }
        });

    private static (MainWindow Window, MainViewModel Vm, ServiceProvider Services) CreateWindow(VacuumModelSetting model)
    {
        var factory = new TestDbFactory(new DbContextOptionsBuilder<AppDbContext>().Options);
        var hw = new HardwareManager();
        var engine = new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var vm = new MainViewModel(new OnlineTestRepository(factory), hw, engine);
        vm.LoadModelForDisplay(model);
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
            await FlushUiAsync();
        }
    }

    private static Task FlushUiAsync() => Application.Current.Dispatcher
        .InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private static T Require<T>(FrameworkElement window, string name) where T : FrameworkElement
        => Assert.IsAssignableFrom<T>(window.FindName(name));

    private static void AssertFullyVisible(FrameworkElement viewport, FrameworkElement element, string what)
    {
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
