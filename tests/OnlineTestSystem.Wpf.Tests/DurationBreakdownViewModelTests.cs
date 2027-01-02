using System.Windows;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 主页耗时明细：待机基准、测试中实时 ETA、完成后的自适应节省/最耗时瓶颈与稳定超时预警。
/// </summary>
[Collection(WpfCollection.Name)]
public class DurationBreakdownViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task IdlePlan_ShowsBaselinePerStepAndAdaptiveHint()
        => ui.RunAsync(async () =>
        {
            var (vm, hw, _) = await CreateViewModelAsync();
            await using (hw)
            {
                ConfigureModel(vm, adaptive: true);
                vm.RefreshWorkflowSteps(0, TestPhase.Idle, JudgementStatus.NotTested);

                Assert.Equal(Loc.T("DurationCaptionPlan", "基准"), vm.DurationCaption);
                Assert.Equal(Loc.F("DurationValueSeconds", "{0:0.0} s", 26.0), vm.DurationTotalText);
                Assert.Equal(
                    Loc.F("DurationInsightPlanAdaptive", "预计单台耗时 {0:0.#} s · 共 {1} 步 · 已启用自适应稳定", 26.0, 2),
                    vm.DurationInsightText);
                Assert.Equal(2, vm.WorkflowSteps.Count);
                Assert.Equal(Loc.F("DurationValuePlanned", "{0:0} s", 16), vm.WorkflowSteps[0].DurationText);
                Assert.Equal(Loc.T("DurationStepPendingAdaptive", "待执行 · 自适应"), vm.WorkflowSteps[0].DurationDetailText);
                Assert.Equal("Pending", vm.WorkflowSteps[0].DurationTone);
                Assert.False(vm.WorkflowSteps[0].ShowDurationBar);
            }
        });

    [Fact]
    public Task TestingSnapshot_ShowsLiveTotalEtaAndActiveStepElapsed()
        => ui.RunAsync(async () =>
        {
            var (vm, hw, _) = await CreateViewModelAsync();
            await using (hw)
            {
                ConfigureModel(vm, adaptive: true);
                var baseTime = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.WaitingStabilize,
                    StepIndex = 1,
                    TotalSteps = 2,
                    StepRemainingSeconds = 8,
                    ElapsedSeconds = 5,
                    ElapsedMilliseconds = 5000,
                    LiveElectricUpdatedAt = baseTime,
                    LiveRevision = 1,
                    StepTimings = new[]
                    {
                        Timing(TestSteps.Open, 1, 16, 0, 5000, active: true, completed: false),
                        Timing(TestSteps.Vac, 2, 10, 0, 0, active: false, completed: false)
                    }
                });
                await FlushUiAsync();

                Assert.Equal(Loc.T("DurationCaptionElapsed", "已用"), vm.DurationCaption);
                Assert.Equal(Loc.F("DurationValueSeconds", "{0:0.0} s", 5.0), vm.DurationTotalText);
                Assert.Equal(
                    Loc.F("DurationInsightTesting", "预计还需 {0:0} s · 预计总耗时 {1:0.0} s · 基准 {2:0.#} s", 18.0, 23.0, 26.0),
                    vm.DurationInsightText);
                Assert.Equal("Active", vm.WorkflowSteps[0].DurationTone);
                Assert.True(vm.WorkflowSteps[0].ShowDurationBar);

                // 实时秒数推进：当前步骤耗时与剩余 ETA 同步刷新。
                vm.OnLiveUpdated(new LiveSnapshot(
                    new ElectricReading(220, 3.45, 690, 50), baseTime.AddSeconds(1), 6, true, 2));
                await FlushUiAsync();

                Assert.Equal(Loc.F("DurationValueSeconds", "{0:0.0} s", 6.0), vm.WorkflowSteps[0].DurationText);
                Assert.Equal(
                    Loc.F("DurationInsightTesting", "预计还需 {0:0} s · 预计总耗时 {1:0.0} s · 基准 {2:0.#} s", 18.0, 24.0, 26.0),
                    vm.DurationInsightText);
            }
        });

    [Fact]
    public Task CompletedSnapshot_ReportsAdaptiveSavingsAndSlowestStep()
        => ui.RunAsync(async () =>
        {
            var (vm, hw, _) = await CreateViewModelAsync();
            await using (hw)
            {
                ConfigureModel(vm, adaptive: true);
                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.Completed,
                    OverallStatus = JudgementStatus.Ok,
                    StepIndex = 2,
                    TotalSteps = 2,
                    ElapsedSeconds = 31,
                    ElapsedMilliseconds = 31000,
                    LiveRevision = 1,
                    StepTimings = new[]
                    {
                        Timing(TestSteps.Open, 1, 16, 0, 6000, active: false, completed: true,
                            mode: StabilityModes.AdaptiveStable),
                        Timing(TestSteps.Vac, 2, 10, 6000, 10500, active: false, completed: true,
                            mode: StabilityModes.Fixed)
                    }
                });
                await FlushUiAsync();

                Assert.Equal(Loc.T("DurationCaptionTotal", "总耗时"), vm.DurationCaption);
                Assert.Equal(Loc.F("DurationValueSeconds", "{0:0.0} s", 31.0), vm.DurationTotalText);
                var openTitle = vm.WorkflowSteps[0].Title;
                var vacTitle = vm.WorkflowSteps[1].Title;
                Assert.Equal(openTitle, Loc.T("ChkFullOpenTest", "Full Open Test"));
                Assert.Equal(vacTitle, Loc.T("ChkFullClosedVac", "Full Closed Test"));

                Assert.Equal("Fast", vm.WorkflowSteps[0].DurationTone);
                Assert.Equal(
                    Loc.F("DurationStepAdaptiveFast", "自适应 · 快 {0:0.0}s", 10.0),
                    vm.WorkflowSteps[0].DurationDetailText);
                Assert.Contains(Loc.T("DurationStepBottleneckSuffix", " · 最耗时"), vm.WorkflowSteps[1].DurationDetailText);
                Assert.Equal("Good", vm.DurationInsightTone);
                Assert.Equal(
                    Loc.F("DurationInsightAdaptiveFast", "自适应稳定节省 {0:0.0} s · 步骤合计快 {1:0.0} s", 10.0, 9.5)
                    + " · " + Loc.F("DurationInsightSlowest", "最耗时：{0} {1:0.0} s（{2:0}%）", vacTitle, 10.5, 64.0),
                    vm.DurationInsightText);
            }
        });

    [Fact]
    public Task CompletedSnapshot_FlagsStabilityTimeoutForAttention()
        => ui.RunAsync(async () =>
        {
            var (vm, hw, _) = await CreateViewModelAsync();
            await using (hw)
            {
                ConfigureModel(vm, adaptive: true);
                vm.OnSnapshotUpdated(new TestSnapshot
                {
                    Phase = TestPhase.Completed,
                    OverallStatus = JudgementStatus.Ok,
                    StepIndex = 2,
                    TotalSteps = 2,
                    ElapsedSeconds = 28,
                    ElapsedMilliseconds = 28000,
                    LiveRevision = 1,
                    StepTimings = new[]
                    {
                        Timing(TestSteps.Open, 1, 16, 0, 18000, active: false, completed: true,
                            mode: StabilityModes.AdaptiveTimeout, timedOut: true),
                        Timing(TestSteps.Vac, 2, 10, 18000, 10000, active: false, completed: true,
                            mode: StabilityModes.Fixed)
                    }
                });
                await FlushUiAsync();

                Assert.Equal(Loc.T("DurationCaptionTotal", "总耗时"), vm.DurationCaption);
                Assert.Equal("Warning", vm.DurationInsightTone);
                Assert.Equal("Timeout", vm.WorkflowSteps[0].DurationTone);
                Assert.Equal(
                    Loc.F("DurationStepTimeout", "稳定超时 · +{0:0.0}s", 2.0)
                    + Loc.T("DurationStepBottleneckSuffix", " · 最耗时"),
                    vm.WorkflowSteps[0].DurationDetailText);
                Assert.Equal(
                    Loc.F("DurationInsightTimeout",
                        "稳定超时：{0}（+{1:0.0} s），建议检查产品稳定性或气路密封",
                        Loc.T("ChkFullOpenTest", "Full Open Test"), 2.0),
                    vm.DurationInsightText);
            }
        });

    private static StepTimingInfo Timing(
        string step,
        int order,
        int plannedSeconds,
        long startOffsetMs,
        long elapsedMs,
        bool active,
        bool completed,
        string mode = "",
        bool timedOut = false)
        => new(step, order, plannedSeconds, startOffsetMs, elapsedMs, active, completed, mode, timedOut);

    private static void ConfigureModel(MainViewModel vm, bool adaptive)
    {
        vm.ActiveModel.EnableOpenTest = true;
        vm.ActiveModel.EnableEta1Test = false;
        vm.ActiveModel.EnableEta2Test = false;
        vm.ActiveModel.EnableEta3Test = false;
        vm.ActiveModel.EnableVacTest = true;
        vm.ActiveModel.QTime = 16;
        vm.ActiveModel.VacTime = 10;
        vm.ActiveModel.AdaptiveStabilityEnabled = adaptive;
        vm.ActiveModel.AdaptiveStabilitySteps = string.Empty;
    }

    private static async Task<(MainViewModel Vm, HardwareManager Hw, TestEngine Engine)> CreateViewModelAsync()
    {
        var hw = new HardwareManager();
        await hw.ApplySettingsAsync(new AppRuntimeSettings { UseMockHardware = true }, 220);
        var factory = new TestDbFactory(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options);
        var repo = new OnlineTestRepository(factory);
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        var vm = new MainViewModel(repo, hw, engine);
        return (vm, hw, engine);
    }

    private static Task FlushUiAsync() => Application.Current!.Dispatcher
        .InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
