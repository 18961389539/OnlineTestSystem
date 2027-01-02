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
/// 主界面快照刷新：高频实时帧合并、未变化值不格式化/不触发通知、NG 原因缓存。
/// </summary>
[Collection(WpfCollection.Name)]
public class SnapshotRefreshViewModelTests(WpfDispatcherFixture ui)
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public Task LiveFrames_CoalesceToLatest_AndSkipUnchangedValues()
        => ui.RunAsync(async () =>
        {
            var (vm, _, _) = await CreateViewModelAsync();

            var counts = new Dictionary<string, int>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is { } name)
                    counts[name] = counts.GetValueOrDefault(name) + 1;
            };

            var env = new EnvironmentReading(20, 60, 101.3, "Sensor", EnvironmentDataQuality.Measured);
            vm.OnSnapshotUpdated(new TestSnapshot
            {
                Phase = TestPhase.WaitingStart,
                StepMessage = "Waiting",
                Environment = env,
                LiveElectric = new ElectricReading(220, 3.45, 690, 50),
                LiveElectricUpdatedAt = BaseTime,
                IsLiveElectricAvailable = true,
                ElapsedSeconds = 0,
                LiveRevision = 1
            });
            await FlushUiAsync();

            Assert.Equal("220.00", vm.RtVoltage);
            Assert.Equal("3.45", vm.RtCurrent);
            Assert.Equal("690.00", vm.RtPower);
            Assert.Equal("50", vm.RtFrequency);
            Assert.Equal("0", vm.TestTimeText);
            Assert.Equal("20.0", vm.TemperatureText);
            Assert.True(vm.IsLiveElectricAvailable);

            // UI 线程还没排上时连续到达三帧：只保留最新一帧，属性只通知一次。
            counts.Clear();
            vm.OnLiveUpdated(Live(221, 2, BaseTime));
            vm.OnLiveUpdated(Live(222, 3, BaseTime));
            vm.OnLiveUpdated(Live(223, 4, BaseTime));
            await FlushUiAsync();

            Assert.Equal("223.00", vm.RtVoltage);
            Assert.Equal(1, counts.GetValueOrDefault(nameof(vm.RtVoltage)));
            Assert.Equal(0, counts.GetValueOrDefault(nameof(vm.LastMeterUpdateText)));

            // 数值与显示文案没变（同秒时间戳）：不格式化、不赋值、不重算硬件连接状态。
            counts.Clear();
            vm.OnLiveUpdated(Live(223, 5, BaseTime.AddMilliseconds(500)));
            await FlushUiAsync();

            string[] unchanged =
            [
                nameof(vm.RtVoltage),
                nameof(vm.RtCurrent),
                nameof(vm.RtPower),
                nameof(vm.RtFrequency),
                nameof(vm.TestTimeText),
                nameof(vm.LastMeterUpdateText),
                nameof(vm.HardwareConnectionStatus),
                nameof(vm.HardwareStatusHealthy),
                nameof(vm.IsLiveElectricAvailable)
            ];
            foreach (string property in unchanged)
                Assert.Equal(0, counts.GetValueOrDefault(property));
        });

    [Fact]
    public Task LiveFlowAndVacuum_AppendWaveformSamples_EvenWhenElectricUnchanged()
        => ui.RunAsync(async () =>
        {
            var (vm, _, _) = await CreateViewModelAsync();
            var electric = new ElectricReading(220, 3.45, 690, 50);

            vm.OnLiveUpdated(new LiveSnapshot(electric, BaseTime, 0, true, 1, 45.2, 1.8));
            await FlushUiAsync();
            Assert.Single(vm.WaveformSamples);
            Assert.Equal(45.2, vm.WaveformSamples[0].Flow);
            Assert.Equal(1.8, vm.WaveformSamples[0].Vacuum);

            // 电参数不变但风量/真空度变化：仍要追加采样点，实时曲线才会继续前进。
            vm.OnLiveUpdated(new LiveSnapshot(
                electric, BaseTime.AddMilliseconds(150), 0, true, 2, 46.1, 1.9));
            await FlushUiAsync();
            Assert.Equal(2, vm.WaveformSamples.Count);
            Assert.Equal(46.1, vm.WaveformSamples[^1].Flow);
            Assert.Equal(1.9, vm.WaveformSamples[^1].Vacuum);

            // 内容完全相同的一帧不重复追加。
            vm.OnLiveUpdated(new LiveSnapshot(
                electric, BaseTime.AddMilliseconds(300), 0, true, 3, 46.1, 1.9));
            await FlushUiAsync();
            Assert.Equal(2, vm.WaveformSamples.Count);
        });

    [Fact]
    public Task StructuralSnapshot_SkipsUnchangedEnvironmentAndNgRebuild()
        => ui.RunAsync(async () =>
        {
            var (vm, _, _) = await CreateViewModelAsync();

            var counts = new Dictionary<string, int>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is { } name)
                    counts[name] = counts.GetValueOrDefault(name) + 1;
            };

            var env = new EnvironmentReading(20, 60, 101.3, "Sensor", EnvironmentDataQuality.Measured);
            var snapshot = new TestSnapshot
            {
                Phase = TestPhase.WaitingStabilize,
                StepMessage = "step-1",
                StepIndex = 1,
                TotalSteps = 3,
                StepRemainingSeconds = 5,
                Environment = env,
                LiveElectric = new ElectricReading(220, 3.45, 690, 50),
                LiveElectricUpdatedAt = BaseTime,
                IsLiveElectricAvailable = true,
                LiveRevision = 1
            };
            vm.OnSnapshotUpdated(snapshot);
            await FlushUiAsync();

            // 只改了 StepMessage：环境文本、进度文案不应重新格式化或通知。
            counts.Clear();
            vm.OnSnapshotUpdated(snapshot with { StepMessage = "step-1b" });
            await FlushUiAsync();
            foreach (string property in new[]
                     {
                         nameof(vm.TemperatureText),
                         nameof(vm.HumidityText),
                         nameof(vm.PressureText),
                         nameof(vm.EnvironmentQualityHint),
                         nameof(vm.ProgressText),
                         nameof(vm.WorkflowSteps)
                     })
                Assert.Equal(0, counts.GetValueOrDefault(property));

            // NG 判定列表引用未变：不重拼合超差原因；列表换了才重算。
            var judgements = new List<StepJudgement>
            {
                new(TestSteps.Open, JudgeItemKeys.Power, 800, 0, 700, JudgementStatus.Ng)
            };
            var ng = snapshot with
            {
                Phase = TestPhase.Finalizing,
                OverallStatus = JudgementStatus.Ng,
                StepJudgements = judgements
            };
            vm.OnSnapshotUpdated(ng);
            await FlushUiAsync();
            Assert.NotEmpty(vm.NgReasonText);

            counts.Clear();
            vm.OnSnapshotUpdated(ng with { StepMessage = "step-ng-poll" });
            await FlushUiAsync();
            Assert.Equal(0, counts.GetValueOrDefault(nameof(vm.NgReasonText)));

            counts.Clear();
            vm.OnSnapshotUpdated(ng with
            {
                StepJudgements = [new(TestSteps.Open, JudgeItemKeys.Flow, 1, 2, 3, JudgementStatus.Ng)]
            });
            await FlushUiAsync();
            Assert.Equal(1, counts.GetValueOrDefault(nameof(vm.NgReasonText)));
        });

    /// <summary>
    /// 判定项 NG 停机：界面锁定并给出两个确认动作，结束判 NG 后未执行的步骤不能显示成 Done。
    /// </summary>
    [Fact]
    public Task NgHoldSnapshot_LocksBenchAndExposesBothConfirmActions()
        => ui.RunAsync(async () =>
        {
            var (vm, _, _) = await CreateViewModelAsync();
            vm.ActiveModel.EnableOpenTest = true;
            vm.ActiveModel.EnableEta1Test = false;
            vm.ActiveModel.EnableEta2Test = false;
            vm.ActiveModel.EnableEta3Test = false;
            vm.ActiveModel.EnableVacTest = true;

            var judgements = new List<StepJudgement>
            {
                new(TestSteps.Open, JudgeItemKeys.Flow, 1, 10, 20, JudgementStatus.Ng)
            };
            vm.OnSnapshotUpdated(new TestSnapshot
            {
                Phase = TestPhase.WaitingNgConfirm,
                OverallStatus = JudgementStatus.Ng,
                StepIndex = 1,
                TotalSteps = 2,
                StepProgress = 1,
                CanContinueAfterNgHold = true,
                StepJudgements = judgements,
                StepMessage = Loc.T("StepNgHold", "NG detected - test stopped, waiting for manual confirmation"),
                LiveRevision = 1
            });
            await FlushUiAsync();

            Assert.True(vm.IsNgHoldPending);
            Assert.True(vm.CanContinueAfterNgHold);
            Assert.True(vm.IsTesting);
            Assert.False(vm.CanSwitchPage);
            Assert.Equal("Danger", vm.OperatorActionTone);
            Assert.Equal(
                Loc.T("ActionTitleNgHold", "NG detected - stopped for confirmation"),
                vm.OperatorActionTitle);
            Assert.Equal(
                Loc.T("ActionDetailNgHold",
                    "Power was cut and outputs were reset. Inspect the product, then choose Continue remaining steps or End as NG."),
                vm.OperatorActionDetail);
            Assert.Equal("NG", vm.OverallVerdictText);
            Assert.NotEmpty(vm.NgReasonText);
            Assert.Equal("Failed", vm.WorkflowSteps[0].State);
            Assert.Equal("Pending", vm.WorkflowSteps[1].State);

            // 没有引擎等待门闩时点击命令只是安全返回，不会抛异常。
            vm.ContinueAfterNgHoldCommand.Execute(null);
            vm.EndTestAsNgAfterHoldCommand.Execute(null);

            // 「结束判 NG」后的完成态：确认按钮收回、测试台解锁，未执行的步骤保持 Pending。
            vm.OnSnapshotUpdated(new TestSnapshot
            {
                Phase = TestPhase.Completed,
                OverallStatus = JudgementStatus.Ng,
                StepIndex = 1,
                TotalSteps = 2,
                StepJudgements = judgements,
                StepMessage = "Test NG,Please Retest",
                ReleaseDecision = ReleaseDecision.Forbidden,
                LiveRevision = 2
            });
            await FlushUiAsync();

            Assert.False(vm.IsNgHoldPending);
            Assert.False(vm.CanContinueAfterNgHold);
            Assert.False(vm.IsTesting);
            Assert.Equal("Failed", vm.WorkflowSteps[0].State);
            Assert.Equal("Pending", vm.WorkflowSteps[1].State);
        });

    /// <summary>
    /// 主界面环境降级提示：原因码必须显示为本地化短语（未配置环境传感器），
    /// 不能出现 SensorNotConfigured；未知原因码回退到质量等级文案。
    /// </summary>
    [Fact]
    public Task EnvironmentFallbackHint_ShowsLocalizedReason_NotInternalCode()
        => ui.RunAsync(async () =>
        {
            var (vm, _, _) = await CreateViewModelAsync();

            var fallback = new EnvironmentReading(
                20, 60, 101.3, "Default", EnvironmentDataQuality.Default,
                FallbackReason: EnvironmentReasonCodes.SensorNotConfigured);
            vm.OnSnapshotUpdated(new TestSnapshot
            {
                Phase = TestPhase.WaitingStart,
                Environment = fallback,
                LiveRevision = 1
            });
            await FlushUiAsync();

            Assert.True(vm.IsEnvironmentFallback);
            Assert.Equal("默认环境值参与计算（未配置环境传感器）", vm.EnvironmentQualityHint);
            Assert.DoesNotContain(EnvironmentReasonCodes.SensorNotConfigured, vm.EnvironmentQualityHint);

            // 未知/未来新增的原因码也不能把内部字符串带到界面：回退到质量等级文案。
            var mixedUnknown = fallback with
            {
                Quality = EnvironmentDataQuality.Mixed,
                FallbackReason = "FutureInternalCode"
            };
            vm.OnSnapshotUpdated(new TestSnapshot
            {
                Phase = TestPhase.WaitingStart,
                Environment = mixedUnknown,
                LiveRevision = 2
            });
            await FlushUiAsync();

            Assert.DoesNotContain("FutureInternalCode", vm.EnvironmentQualityHint);
            Assert.Equal("默认环境值参与计算（传感器与默认值混合）", vm.EnvironmentQualityHint);
        });

    [Fact]
    public Task DuplicateLiveContent_DoesNotRescheduleUiOrAdvanceAppliedRevision()
        => ui.RunAsync(async () =>
        {
            var (vm, _, _) = await CreateViewModelAsync();
            var snapshot = new TestSnapshot
            {
                Phase = TestPhase.WaitingStart,
                LiveElectric = new ElectricReading(220, 3.45, 690, 50),
                LiveElectricUpdatedAt = BaseTime,
                IsLiveElectricAvailable = true,
                ElapsedSeconds = 0,
                LiveRevision = 1
            };
            vm.OnSnapshotUpdated(snapshot);
            await FlushUiAsync();
            Assert.Equal(1, vm.AppliedLiveRevision);

            var counts = new Dictionary<string, int>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is { } name)
                    counts[name] = counts.GetValueOrDefault(name) + 1;
            };

            // 与已应用帧内容相同（同秒时间戳）：即使 Revision 增长，也不排队 UI 刷新、不推进已应用版本。
            vm.OnLiveUpdated(new LiveSnapshot(
                new ElectricReading(220, 3.45, 690, 50), BaseTime.AddMilliseconds(400), 0, true, 2));
            await FlushUiAsync();
            Assert.Equal(1, vm.AppliedLiveRevision);
            Assert.Equal(0, counts.GetValueOrDefault(nameof(vm.RtVoltage)));
            Assert.Equal(0, counts.GetValueOrDefault(nameof(vm.LastMeterUpdateText)));

            // 数值变化才应用并推进版本。
            vm.OnLiveUpdated(Live(221, 3, BaseTime.AddMilliseconds(500)));
            await FlushUiAsync();
            Assert.Equal("221.00", vm.RtVoltage);
            Assert.Equal(3, vm.AppliedLiveRevision);
        });

    [Fact]
    public Task HiddenPageOrMinimizedWindow_PausesLiveDisplay_AndReturnsToActive()
        => ui.RunAsync(async () =>
        {
            var (vm, _, engine) = await CreateViewModelAsync();
            var firstLive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.LiveUpdated += _ => firstLive.TrySetResult();
            engine.StartMonitor();
            try
            {
                await firstLive.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.True(engine.IsLiveDisplayActive);
                Assert.True(vm.LiveDisplayActive);

                vm.CurrentPage = WorkbenchPage.History;
                Assert.False(engine.IsLiveDisplayActive);
                Assert.False(vm.LiveDisplayActive);

                vm.CurrentPage = WorkbenchPage.TestBench;
                Assert.True(engine.IsLiveDisplayActive);
                Assert.True(vm.LiveDisplayActive);

                vm.SetWindowDisplayVisible(false);
                Assert.False(engine.IsLiveDisplayActive);
                vm.SetWindowDisplayVisible(true);
                Assert.True(engine.IsLiveDisplayActive);
            }
            finally
            {
                await engine.StopMonitorAsync();
            }
        });

    private static LiveSnapshot Live(double voltage, long revision, DateTimeOffset updatedAt)
        => new(new ElectricReading(voltage, 3.45, 690, 50), updatedAt, 0, true, revision);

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

    private static Task FlushUiAsync() => Application.Current.Dispatcher
        .InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
