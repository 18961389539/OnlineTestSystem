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
/// 中栏测量区由当前配方驱动：只显示配方实际判定的「步骤 × 指标」，
/// 视口足够时保持舒适单列，项数较多放不下时自动切换多列/紧凑行并尽量一屏显示全部项；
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
    public Task RecipeWithManyJudgedItems_AdaptsLayoutToShowAllRowsWithoutPageScroll()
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

                    // 自适应布局：25 项自动切换为紧凑多列，目标工作区内整屏显示，不再需要翻页滚动。
                    Assert.All(vm.MeasurementGroups, g => Assert.True(g.Columns >= 2,
                        $"group {g.Step} should use multiple columns, got {g.Columns}"));
                    Assert.All(vm.MeasurementGroups.SelectMany(g => g.Items),
                        item => Assert.True(item.IsCompact, $"{item.Step}/{item.ItemKey} should be compact"));

                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    Assert.True(measurementScroll.ScrollableHeight <= 0.5,
                        $"adaptive layout should fit 25 rows without scroll, scrollable={measurementScroll.ScrollableHeight:0.0}, " +
                        $"viewport={measurementScroll.ViewportHeight:0.0}, columns={vm.MeasurementGroups[0].Columns}");
                    Assert.True(measurementScroll.ScrollableWidth <= 0.5,
                        $"adaptive layout should not overflow horizontally, scrollable={measurementScroll.ScrollableWidth:0.0}");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                    var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                    Assert.True(pageScroll.ScrollableHeight <= 0.5,
                        $"page must not scroll with 25 rows, scrollable={pageScroll.ScrollableHeight:0.0}");

                    // 所有行（含最后一组最后一行）都必须在测量区视口内完整可见。
                    foreach (var row in rows)
                    {
                        var rowBounds = row.TransformToAncestor(measurementScroll)
                            .TransformBounds(new Rect(row.RenderSize));
                        Assert.True(rowBounds.Top >= -0.5 && rowBounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                            $"row {row.Label} clipped vertically: top={rowBounds.Top:0.0}, bottom={rowBounds.Bottom:0.0}, " +
                            $"viewport={measurementScroll.ViewportHeight:0.0}");
                        Assert.True(rowBounds.Left >= -0.5 && rowBounds.Right <= measurementScroll.ViewportWidth + 0.5,
                            $"row {row.Label} clipped horizontally: left={rowBounds.Left:0.0}, right={rowBounds.Right:0.0}, " +
                            $"viewport={measurementScroll.ViewportWidth:0.0}");
                    }
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.1)]
    public Task FifteenItems_AtTargetWorkArea_AdaptToMultipleColumnsWithoutScroll(double uiScale)
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(uiScale, persist: false);
                var model = CreateFifteenItemModel();
                Assert.Equal(15, TestPlan.Build(model).Steps.Sum(s => s.JudgeItems.Count));

                var (window, vm, services) = CreateWindow(model);
                using (services)
                {
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, WorkAreaWidth - MaxWindowChromeMargin * 2,
                        WorkAreaHeight - MaxWindowChromeMargin * 2);

                    Assert.Equal(15, vm.MeasurementItemCount);
                    Assert.Equal(3, vm.MeasurementGroups.Count);
                    Assert.Equal(15, Descendants<MeasurementRow>(content).Count());

                    // 15 项在工位目标分辨率下自动多列展示，整屏可见无需翻页。
                    Assert.All(vm.MeasurementGroups, g => Assert.True(g.Columns >= 2,
                        $"group {g.Step} should use multiple columns at scale {uiScale}, got {g.Columns}"));
                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    Assert.True(measurementScroll.ScrollableHeight <= 0.5,
                        $"15 rows should fit without scroll at scale {uiScale}, scrollable={measurementScroll.ScrollableHeight:0.0}");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");
                    var pageScroll = (ScrollViewer)window.FindName("MainContentScrollViewer");
                    Assert.True(pageScroll.ScrollableHeight <= 0.5,
                        $"page must not scroll, scrollable={pageScroll.ScrollableHeight:0.0}");

                    foreach (var row in Descendants<MeasurementRow>(content))
                    {
                        var rowBounds = row.TransformToAncestor(measurementScroll)
                            .TransformBounds(new Rect(row.RenderSize));
                        Assert.True(rowBounds.Top >= -0.5 && rowBounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                            $"row {row.Label} clipped vertically at scale {uiScale}: top={rowBounds.Top:0.0}, " +
                            $"bottom={rowBounds.Bottom:0.0}, viewport={measurementScroll.ViewportHeight:0.0}");
                    }
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    [Fact]
    public Task FifteenItems_NarrowWindow_UsesCompactTwoColumnsWithoutScroll()
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(1.1, persist: false);
                var model = CreateFifteenItemModel();
                var (window, vm, services) = CreateWindow(model);
                using (services)
                {
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, 1366 - MaxWindowChromeMargin * 2, 768 - MaxWindowChromeMargin * 2);

                    Assert.Equal(15, vm.MeasurementItemCount);
                    Assert.Equal(3, vm.MeasurementGroups.Count);
                    Assert.All(vm.MeasurementGroups, g => Assert.Equal(2, g.Columns));
                    Assert.All(vm.MeasurementGroups.SelectMany(g => g.Items),
                        item => Assert.True(item.IsCompact, $"{item.Step}/{item.ItemKey} should be compact at 1366x768"));

                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    Assert.True(measurementScroll.ScrollableHeight <= 0.5,
                        $"compact multi-column should fit 15 rows at 1366x768, scrollable={measurementScroll.ScrollableHeight:0.0}, " +
                        $"viewport={measurementScroll.ViewportHeight:0.0}, columns={vm.MeasurementGroups[0].Columns}");
                    Assert.True(measurementScroll.ScrollableWidth <= 0.5,
                        $"compact multi-column must not overflow horizontally, scrollable={measurementScroll.ScrollableWidth:0.0}");
                    AssertFullyVisible(content, Require<FrameworkElement>(window, "VerdictBar"), "VerdictBar");

                    // 紧凑模板同样显示实测值/判定与标尺：OK 与 NG 都要落到对应行。
                    vm.OnSnapshotUpdated(new TestSnapshot
                    {
                        StepJudgements =
                        [
                            new(TestSteps.Open, JudgeItemKeys.Power, 690, 100, 800, JudgementStatus.Ok),
                            new(TestSteps.Eta2, JudgeItemKeys.Current, 12.5, 0, 10, JudgementStatus.Ng)
                        ]
                    });
                    await FlushUiAsync();
                    content.UpdateLayout();

                    var rows = Descendants<MeasurementRow>(content).ToArray();
                    var openPower = rows[0];
                    Assert.Equal("690.00", openPower.Value.DisplayValue);
                    Assert.Equal(JudgementStatus.Ok, openPower.Value.Status);
                    Assert.Equal(Visibility.Collapsed,
                        ((FrameworkElement)openPower.FindName("ComfortableLayout")).Visibility);
                    Assert.Equal(Visibility.Visible,
                        ((FrameworkElement)openPower.FindName("CompactLayout")).Visibility);
                    var eta2Current = rows[13];
                    Assert.Equal("12.50", eta2Current.Value.DisplayValue);
                    Assert.Equal(JudgementStatus.Ng, eta2Current.Value.Status);
                    Assert.Equal(Visibility.Visible,
                        ((FrameworkElement)eta2Current.FindName("CompactMarkerDot")).Visibility);
                }
            }
            finally
            {
                App.ApplyUiScale(originalScale, persist: false);
            }
        });

    [Fact]
    public void AdaptiveLayoutChooser_PrefersComfortable_ThenCompact_ThenMostColumns()
    {
        Assert.Equal(new MainWindow.MeasurementLayout(false, 1),
            MainWindow.ChooseMeasurementLayout([2], 691, 582, 1.0));
        Assert.Equal(new MainWindow.MeasurementLayout(false, 2),
            MainWindow.ChooseMeasurementLayout([6, 6, 3], 691, 582, 1.0));
        Assert.Equal(new MainWindow.MeasurementLayout(true, 2),
            MainWindow.ChooseMeasurementLayout([6, 6, 3], 583, 532, 1.1));
        Assert.Equal(new MainWindow.MeasurementLayout(true, 3),
            MainWindow.ChooseMeasurementLayout([4, 6, 6, 6, 3], 691, 582, 1.0));
        Assert.Equal(new MainWindow.MeasurementLayout(true, 2),
            MainWindow.ChooseMeasurementLayout([4, 6, 6, 6, 3], 583, 532, 1.1));
        Assert.Equal(new MainWindow.MeasurementLayout(true, 1),
            MainWindow.ChooseMeasurementLayout([6], 340, 300, 1.0));
        // 窄于舒适行最小列宽时即使项数少也切紧凑行，避免上下限列被裁掉。
        Assert.Equal(new MainWindow.MeasurementLayout(true, 1),
            MainWindow.ChooseMeasurementLayout([2], 298, 582, 1.0));
        Assert.Equal(new MainWindow.MeasurementLayout(false, 1),
            MainWindow.ChooseMeasurementLayout([2], 336, 582, 1.0));
    }

    [Fact]
    public Task ActiveStep_IsHighlightedAndScrolledIntoView_WhenMeasurementAreaOverflows()
        => ui.RunAsync(async () =>
        {
            double originalScale = App.UiScale;
            try
            {
                App.ApplyUiScale(1.0, persist: false);
                var model = new VacuumModelSetting
                {
                    ModelName = "ALL-STEPS-SCROLL",
                    EnableOpenTest = true,
                    EnableEta1Test = true,
                    EnableEta2Test = true,
                    EnableEta3Test = true,
                    EnableVacTest = true
                };
                model.EnsureStepLimits();
                var (window, vm, services) = CreateWindow(model);
                using (services)
                {
                    var content = (FrameworkElement)window.Content;
                    await LayoutAsync(content, 1366 - MaxWindowChromeMargin * 2, 720 - MaxWindowChromeMargin * 2);

                    var measurementScroll = Require<ScrollViewer>(window, "MeasurementScrollViewer");
                    Assert.True(measurementScroll.ScrollableHeight > 0.5,
                        "test setup must overflow the measurement area");

                    // 第 4 步（效率3）开始时：对应分组高亮并自动滚动到视口内。
                    vm.OnSnapshotUpdated(new TestSnapshot
                    {
                        Phase = TestPhase.Sampling,
                        StepIndex = 4,
                        TotalSteps = 5
                    });
                    await FlushUiAsync();
                    content.UpdateLayout();
                    await FlushUiAsync();

                    Assert.True(vm.IsTesting);
                    var active = Assert.Single(vm.MeasurementGroups.Where(g => g.IsActive));
                    Assert.Equal(TestSteps.Eta3, active.Step);

                    var groupsControl = Require<ItemsControl>(window, "MeasurementGroupsControl");
                    int activeIndex = vm.MeasurementGroups.IndexOf(active);
                    var container = Assert.IsAssignableFrom<FrameworkElement>(
                        groupsControl.ItemContainerGenerator.ContainerFromIndex(activeIndex));
                    var bounds = container.TransformToAncestor(measurementScroll)
                        .TransformBounds(new Rect(container.RenderSize));
                    Assert.True(bounds.Top >= -0.5 && bounds.Bottom <= measurementScroll.ViewportHeight + 0.5,
                        $"active group not brought into view: top={bounds.Top:0.0}, bottom={bounds.Bottom:0.0}, " +
                        $"viewport={measurementScroll.ViewportHeight:0.0}, offset={measurementScroll.VerticalOffset:0.0}");
                    Assert.True(measurementScroll.VerticalOffset > 0.5,
                        "active group below the fold should trigger auto-scroll");

                    // 测试结束后取消高亮。
                    vm.OnSnapshotUpdated(new TestSnapshot { Phase = TestPhase.Completed, OverallStatus = JudgementStatus.Ok });
                    await FlushUiAsync();
                    Assert.DoesNotContain(vm.MeasurementGroups, g => g.IsActive);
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

    private static VacuumModelSetting CreateFifteenItemModel()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "FIFTEEN-ITEMS",
            EnableOpenTest = true,
            EnableEta1Test = true,
            EnableEta2Test = true,
            EnableEta3Test = false,
            EnableVacTest = false
        };
        model.EnsureStepLimits();
        string allItems = string.Join(",", TestSteps.ItemOrder);
        model.GetStepLimit(TestSteps.Open).JudgedItems = allItems;
        model.GetStepLimit(TestSteps.Eta1).JudgedItems = allItems;
        model.GetStepLimit(TestSteps.Eta2).JudgedItems =
            $"{JudgeItemKeys.Power},{JudgeItemKeys.Current},{JudgeItemKeys.Vacuum}";
        return model;
    }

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
