using System.Globalization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 主页「耗时明细」：总耗时、逐步骤计划/实际耗时、与配方基准的差值，
/// 以及自动摘要（自适应稳定节省、稳定超时预警、最耗时瓶颈与测试中预计完成时间）。
/// </summary>
public partial class MainViewModel
{
    private const double DurationOnTimeToleranceSeconds = 1.0;

    private IReadOnlyList<StepTimingInfo> _persistedStepTimings = Array.Empty<StepTimingInfo>();
    private long _persistedTotalMs;
    private string _persistedTimingModel = string.Empty;
    private int _liveElapsedSeconds = -1;

    /// <summary>
    /// 重启后从最近一条测试记录的原始步骤明细恢复耗时明细；
    /// 老记录没有原始明细、或记录属于其它机种时自动退回按当前配方展示基准时长。
    /// </summary>
    private async Task LoadPersistedRunTimingAsync(TestRecord? record)
    {
        try
        {
            if (record == null || string.IsNullOrWhiteSpace(record.RecId))
            {
                _persistedStepTimings = Array.Empty<StepTimingInfo>();
                _persistedTotalMs = 0;
                _persistedTimingModel = string.Empty;
                return;
            }

            var run = await _repo.GetTestRunAsync(record.RecId);
            var steps = await _repo.GetTestStepsAsync(record.RecId);
            _persistedTimingModel = record.ModelName ?? string.Empty;
            _persistedTotalMs = run is { DurationMs: > 0 }
                ? run.DurationMs
                : steps.Sum(x => x.DurationMs);

            if (steps.Count == 0)
            {
                _persistedStepTimings = Array.Empty<StepTimingInfo>();
                return;
            }

            var timings = new List<StepTimingInfo>(steps.Count);
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                timings.Add(new StepTimingInfo(
                    step.Step,
                    step.StepOrder > 0 ? step.StepOrder : i + 1,
                    TestSteps.Duration(ActiveModel, step.Step),
                    StartOffsetMs: 0,
                    ElapsedMs: step.DurationMs,
                    IsActive: false,
                    IsCompleted: true,
                    StabilityMode: step.StabilityMode ?? string.Empty,
                    StabilityTimedOut: step.StabilityTimedOut));
            }
            _persistedStepTimings = timings;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load persisted run timing for the last test");
            _persistedStepTimings = Array.Empty<StepTimingInfo>();
            _persistedTotalMs = 0;
            _persistedTimingModel = string.Empty;
        }
    }

    /// <summary>实时秒数变化（1Hz）时驱动测试中的总耗时/预计完成时间/当前步骤耗时刷新。</summary>
    private void OnLiveElapsedUpdated(int elapsedSeconds)
    {
        _liveElapsedSeconds = elapsedSeconds;
        if (IsTesting && WorkflowSteps.Count > 0)
            RefreshWorkflowSteps(StepIndex, CurrentPhase, OverallStatus);
    }

    private IReadOnlyList<StepTimingInfo> ResolveStepTimings(IReadOnlyList<string> stepIds, out bool fromPersisted)
    {
        fromPersisted = false;
        var snapshot = _lastAppliedSnapshot;
        if (snapshot is not null && StepTimingsMatch(snapshot.StepTimings, stepIds))
            return snapshot.StepTimings;

        if (!IsTesting
            && string.Equals(_persistedTimingModel, ActiveModel.ModelName, StringComparison.OrdinalIgnoreCase)
            && StepTimingsMatch(_persistedStepTimings, stepIds))
        {
            fromPersisted = true;
            return _persistedStepTimings;
        }

        return BuildPlannedStepTimings(stepIds);
    }

    private bool StepTimingsMatch(IReadOnlyList<StepTimingInfo> timings, IReadOnlyList<string> stepIds)
    {
        if (timings.Count != stepIds.Count) return false;
        for (int i = 0; i < stepIds.Count; i++)
        {
            if (!string.Equals(timings[i].Step, stepIds[i], StringComparison.OrdinalIgnoreCase))
                return false;
            // 配方步骤时长被修改后，旧明细的基准已失效：按当前配方重新展示基准，避免拿错基准比较。
            if (timings[i].PlannedSeconds != TestSteps.Duration(ActiveModel, stepIds[i]))
                return false;
        }
        return true;
    }

    private List<StepTimingInfo> BuildPlannedStepTimings(IReadOnlyList<string> stepIds)
    {
        var result = new List<StepTimingInfo>(stepIds.Count);
        for (int i = 0; i < stepIds.Count; i++)
        {
            result.Add(new StepTimingInfo(
                stepIds[i],
                i + 1,
                TestSteps.Duration(ActiveModel, stepIds[i]),
                StartOffsetMs: 0,
                ElapsedMs: 0,
                IsActive: false,
                IsCompleted: false,
                StabilityMode: string.Empty,
                StabilityTimedOut: false));
        }
        return result;
    }

    private void UpdateEmptyDurationSummary()
    {
        DurationCaption = Loc.T("DurationCaptionPlan", "基准");
        DurationTotalText = Loc.F("DurationValueSeconds", "{0:0.0} s", 0.0);
        DurationInsightText = string.Empty;
        DurationInsightTone = "Muted";
    }

    /// <summary>
    /// 生成带耗时明细的步骤卡片，并同步顶部总耗时与智能摘要。
    /// 无论是否重建步骤集合都会刷新摘要文本（属性未变时不触发通知）。
    /// </summary>
    private List<WorkflowStepItem> BuildWorkflowStepItems(
        IReadOnlyList<string> stepIds,
        IReadOnlyList<string> titles,
        IReadOnlyList<string> states,
        TestPhase phase)
    {
        var timings = ResolveStepTimings(stepIds, out bool fromPersisted);
        int count = stepIds.Count;

        long liveMs = Math.Max(0, _liveElapsedSeconds) * 1000L;
        long[] elapsedMs = new long[count];
        long plannedTotalMs = 0;
        long actualStepMs = 0;
        bool hasTimingActual = false;
        for (int i = 0; i < count; i++)
        {
            var timing = timings[i];
            long ms = timing.ElapsedMs;
            if (IsTesting && timing.IsActive && liveMs > timing.StartOffsetMs)
                ms = Math.Max(ms, liveMs - timing.StartOffsetMs);
            elapsedMs[i] = ms;
            plannedTotalMs += (long)Math.Max(0, timing.PlannedSeconds) * 1000L;
            if (timing.IsCompleted) actualStepMs += ms;
            if (timing.IsCompleted || timing.IsActive || timing.ElapsedMs > 0) hasTimingActual = true;
        }

        // 最耗时瓶颈：只统计真正测完的步骤，且至少两步可比才有意义。
        int bottleneckIndex = -1;
        long bottleneckMs = -1;
        int completedSteps = 0;
        for (int i = 0; i < count; i++)
        {
            if (!timings[i].IsCompleted) continue;
            completedSteps++;
            if (elapsedMs[i] > bottleneckMs)
            {
                bottleneckMs = elapsedMs[i];
                bottleneckIndex = i;
            }
        }
        if (completedSteps < 2) bottleneckIndex = -1;

        bool hasActual = hasTimingActual
            || IsTesting
            || phase is TestPhase.Completed or TestPhase.Failed or TestPhase.Unsafe
            || (fromPersisted && _persistedTotalMs > 0);

        var items = new List<WorkflowStepItem>(count);
        for (int i = 0; i < count; i++)
        {
            string stepId = stepIds[i];
            var timing = timings[i];
            string state = states[i];
            int plannedSeconds = Math.Max(0, timing.PlannedSeconds);
            double plannedSec = plannedSeconds;
            double stepElapsedSec = elapsedMs[i] / 1000.0;
            bool adaptiveConfigured = !IsManualTestMode
                && ActiveModel.AdaptiveStabilityEnabled
                && ActiveModel.IsAdaptiveStabilityEnabledFor(stepId);

            string durationText;
            string detailText;
            string tone;
            double ratio = 0;
            bool showBar = false;
            bool stepHasActual = timing.IsCompleted || timing.IsActive || timing.ElapsedMs > 0;

            if (state == "Pending" && !stepHasActual)
            {
                durationText = Loc.F("DurationValuePlanned", "{0:0} s", plannedSeconds);
                detailText = Loc.T(
                    adaptiveConfigured ? "DurationStepPendingAdaptive" : "DurationStepPending",
                    adaptiveConfigured ? "Pending · adaptive" : "Pending");
                tone = "Pending";
            }
            else if (state == "Active")
            {
                durationText = Loc.F("DurationValueSeconds", "{0:0.0} s", stepElapsedSec);
                detailText = Loc.F(
                    adaptiveConfigured ? "DurationStepActiveAdaptive" : "DurationStepActive",
                    adaptiveConfigured ? "Adaptive stabilizing · base {0:0}s" : "Running · base {0:0}s",
                    plannedSeconds);
                tone = "Active";
                showBar = true;
                ratio = plannedSec > 0.1 ? Math.Clamp(stepElapsedSec / plannedSec, 0, 1) : 0;
            }
            else if (state is "Done" or "Failed" or "Pending")
            {
                if (!stepHasActual)
                {
                    durationText = Loc.F("DurationValuePlanned", "{0:0} s", plannedSeconds);
                    detailText = state == "Failed"
                        ? Loc.T("DurationStepFailed", "Not completed")
                        : Loc.F("DurationStepBaseline", "Base {0:0}s", plannedSeconds);
                    tone = state == "Failed" ? "Failed" : "Normal";
                }
                else
                {
                    durationText = Loc.F("DurationValueSeconds", "{0:0.0} s", stepElapsedSec);
                    double delta = stepElapsedSec - plannedSec;
                    bool timedOut = timing.StabilityTimedOut;
                    bool adaptiveStable = string.Equals(
                        timing.StabilityMode, StabilityModes.AdaptiveStable, StringComparison.OrdinalIgnoreCase);

                    if (timedOut)
                    {
                        detailText = Loc.F("DurationStepTimeout", "Stability timeout · +{0:0.0}s", Math.Max(0, delta));
                        tone = "Timeout";
                    }
                    else if (adaptiveStable && delta <= -0.3)
                    {
                        detailText = Loc.F("DurationStepAdaptiveFast", "Adaptive · {0:0.0}s faster", -delta);
                        tone = "Fast";
                    }
                    else if (delta <= -DurationOnTimeToleranceSeconds)
                    {
                        detailText = Loc.F("DurationStepFast", "{0:0.0}s faster", -delta);
                        tone = "Fast";
                    }
                    else if (delta >= DurationOnTimeToleranceSeconds)
                    {
                        detailText = Loc.F("DurationStepSlow", "{0:0.0}s slower", delta);
                        tone = "Slow";
                    }
                    else
                    {
                        detailText = Loc.F("DurationStepOnTime", "Base {0:0}s · on time", plannedSeconds);
                        tone = adaptiveStable ? "Fast" : "Normal";
                    }

                    if (i == bottleneckIndex)
                        detailText += Loc.T("DurationStepBottleneckSuffix", " · slowest");
                    if (state == "Failed") tone = "Failed";
                    showBar = true;
                    ratio = plannedSec > 0.1
                        ? Math.Clamp(stepElapsedSec / plannedSec, 0, 1)
                        : (stepElapsedSec > 0 ? 1 : 0);
                }
            }
            else
            {
                durationText = Loc.F("DurationValuePlanned", "{0:0} s", plannedSeconds);
                detailText = Loc.F("DurationStepBaseline", "Base {0:0}s", plannedSeconds);
                tone = "Pending";
            }

            items.Add(new WorkflowStepItem(i + 1, titles[i], state)
            {
                DurationText = durationText,
                DurationDetailText = detailText,
                DurationTone = tone,
                DurationRatio = ratio,
                ShowDurationBar = showBar
            });
        }

        UpdateDurationSummary(
            stepIds, titles, states, timings, elapsedMs, phase, fromPersisted,
            hasActual, plannedTotalMs, actualStepMs, bottleneckIndex);
        return items;
    }

    private void UpdateDurationSummary(
        IReadOnlyList<string> stepIds,
        IReadOnlyList<string> titles,
        IReadOnlyList<string> states,
        IReadOnlyList<StepTimingInfo> timings,
        long[] elapsedMs,
        TestPhase phase,
        bool fromPersisted,
        bool hasActual,
        long plannedTotalMs,
        long actualStepMs,
        int bottleneckIndex)
    {
        long snapshotElapsedMs = 0;
        if (_lastAppliedSnapshot is { } snap)
        {
            snapshotElapsedMs = snap.ElapsedMilliseconds > 0
                ? snap.ElapsedMilliseconds
                : snap.ElapsedSeconds > 0 ? snap.ElapsedSeconds * 1000L : 0;
        }
        long liveMs = Math.Max(0, _liveElapsedSeconds) * 1000L;

        long totalMs;
        if (!hasActual)
            totalMs = plannedTotalMs;
        else if (fromPersisted)
            totalMs = _persistedTotalMs > 0 ? _persistedTotalMs : actualStepMs;
        else if (IsTesting)
            totalMs = Math.Max(liveMs, snapshotElapsedMs);
        else
            totalMs = snapshotElapsedMs > 0 ? snapshotElapsedMs : actualStepMs;

        double elapsedSec = totalMs / 1000.0;
        double plannedSec = plannedTotalMs / 1000.0;
        double actualStepsSec = actualStepMs / 1000.0;

        string caption;
        string insight;
        string tone;

        if (!hasActual)
        {
            caption = Loc.T("DurationCaptionPlan", "基线");
            bool anyAdaptive = !IsManualTestMode
                && ActiveModel.AdaptiveStabilityEnabled
                && stepIds.Any(ActiveModel.IsAdaptiveStabilityEnabledFor);
            insight = Loc.F(
                anyAdaptive ? "DurationInsightPlanAdaptive" : "DurationInsightPlan",
                anyAdaptive
                    ? "Est. cycle {0:0.#} s · {1} step(s) · adaptive stability on"
                    : "Est. cycle {0:0.#} s · {1} step(s)",
                plannedSec, stepIds.Count);
            tone = "Info";
        }
        else if (IsTesting)
        {
            caption = Loc.T("DurationCaptionElapsed", "已用");
            if (phase == TestPhase.WaitingNgConfirm)
            {
                insight = Loc.F("DurationInsightNgHold", "Waiting for manual confirmation · {0:0.0}s elapsed", elapsedSec);
                tone = "Warning";
            }
            else
            {
                double remainingSec = ComputeRemainingSeconds(states, timings, elapsedMs);
                if (remainingSec > 0.05)
                {
                    double etaTotal = elapsedSec + remainingSec;
                    if (plannedSec > 0 && elapsedSec > plannedSec + 2.0)
                    {
                        insight = Loc.F(
                            "DurationInsightTestingOver",
                            "{0:0.0}s over base · ~{1:0}s left · ETA {2:0.0}s",
                            elapsedSec - plannedSec, remainingSec, etaTotal);
                        tone = "Warning";
                    }
                    else
                    {
                        insight = Loc.F(
                            "DurationInsightTesting",
                            "~{0:0}s left · ETA {1:0.0}s · base {2:0.#}s",
                            remainingSec, etaTotal, plannedSec);
                        tone = "Info";
                    }
                }
                else
                {
                    insight = Loc.F("DurationInsightTestingFinishing", "Sampling/finalizing · {0:0.0}s elapsed", elapsedSec);
                    tone = "Info";
                }
            }
        }
        else
        {
            caption = phase is TestPhase.Completed or TestPhase.Failed or TestPhase.Unsafe
                ? Loc.T("DurationCaptionTotal", "总耗时")
                : Loc.T("DurationCaptionLast", "上次耗时");

            int timeoutIndex = -1;
            double timeoutOver = 0;
            for (int i = 0; i < timings.Count; i++)
            {
                if (!timings[i].IsCompleted || !timings[i].StabilityTimedOut) continue;
                double over = Math.Max(0, elapsedMs[i] / 1000.0 - timings[i].PlannedSeconds);
                if (timeoutIndex < 0 || over > timeoutOver)
                {
                    timeoutIndex = i;
                    timeoutOver = over;
                }
            }

            bool allCompleted = timings.Count > 0 && timings.All(t => t.IsCompleted);
            if (timeoutIndex >= 0)
            {
                insight = Loc.F(
                    "DurationInsightTimeout",
                    "Stability timeout: {0} (+{1:0.0}s) - check product stability or air seal",
                    titles[timeoutIndex], timeoutOver);
                tone = "Warning";
            }
            else if (!allCompleted)
            {
                int completed = 0;
                for (int i = 0; i < timings.Count; i++)
                {
                    if (timings[i].IsCompleted && states[i] != "Pending") completed++;
                }
                if (completed == 0)
                {
                    insight = Loc.F("DurationInsightAborted", "Test not completed · {0:0.0}s elapsed", elapsedSec);
                    tone = "Muted";
                }
                else
                {
                    insight = Loc.F(
                        "DurationInsightPartial",
                        "{0}/{1} step(s) done · step total {2:0.0}s",
                        completed, stepIds.Count, actualStepsSec);
                    AppendSlowestInsight(ref insight, titles, elapsedMs, actualStepMs, bottleneckIndex);
                    tone = "Info";
                }
            }
            else
            {
                double delta = actualStepsSec - plannedSec;
                double adaptiveSaved = 0;
                for (int i = 0; i < timings.Count; i++)
                {
                    if (!timings[i].IsCompleted) continue;
                    if (!string.Equals(timings[i].StabilityMode, StabilityModes.AdaptiveStable, StringComparison.OrdinalIgnoreCase))
                        continue;
                    double saved = timings[i].PlannedSeconds - elapsedMs[i] / 1000.0;
                    if (saved > 0) adaptiveSaved += saved;
                }

                if (adaptiveSaved >= 0.3)
                {
                    if (delta >= 0.5)
                    {
                        insight = Loc.F(
                            "DurationInsightAdaptiveSlow",
                            "Adaptive saved {0:0.0}s · step total {1:0.0}s slower",
                            adaptiveSaved, delta);
                        tone = "Warning";
                    }
                    else
                    {
                        insight = Loc.F(
                            "DurationInsightAdaptiveFast",
                            "Adaptive saved {0:0.0}s · step total {1:0.0}s faster",
                            adaptiveSaved, Math.Abs(delta));
                        tone = "Good";
                    }
                }
                else if (delta <= -DurationOnTimeToleranceSeconds)
                {
                    insight = Loc.F("DurationInsightFast", "Step total {0:0.0}s faster than base", -delta);
                    tone = "Good";
                }
                else if (delta >= DurationOnTimeToleranceSeconds)
                {
                    insight = Loc.F("DurationInsightSlow", "Step total {0:0.0}s slower than base", delta);
                    tone = "Warning";
                }
                else
                {
                    insight = Loc.T("DurationInsightOnTime", "Step total matches the base");
                    tone = "Info";
                }
                AppendSlowestInsight(ref insight, titles, elapsedMs, actualStepMs, bottleneckIndex);
            }
        }

        DurationCaption = caption;
        DurationTotalText = Loc.F("DurationValueSeconds", "{0:0.0} s", elapsedSec);
        DurationInsightText = insight;
        DurationInsightTone = tone;
    }

    private void AppendSlowestInsight(
        ref string insight,
        IReadOnlyList<string> titles,
        long[] elapsedMs,
        long actualStepMs,
        int bottleneckIndex)
    {
        if (bottleneckIndex < 0 || bottleneckIndex >= titles.Count || actualStepMs <= 0) return;
        double sharePct = 100.0 * elapsedMs[bottleneckIndex] / actualStepMs;
        insight += " · " + Loc.F(
            "DurationInsightSlowest",
            "Slowest: {0} {1:0.0}s ({2:0}%)",
            titles[bottleneckIndex],
            elapsedMs[bottleneckIndex] / 1000.0,
            sharePct);
    }

    private double ComputeRemainingSeconds(
        IReadOnlyList<string> states,
        IReadOnlyList<StepTimingInfo> timings,
        long[] elapsedMs)
    {
        double remaining = 0;
        for (int i = 0; i < states.Count; i++)
        {
            switch (states[i])
            {
                case "Pending":
                    remaining += Math.Max(0, timings[i].PlannedSeconds);
                    break;
                case "Active":
                {
                    double planned = Math.Max(0, timings[i].PlannedSeconds);
                    double elapsed = elapsedMs[i] / 1000.0;
                    double stepRemaining = StepRemainingSeconds > 0
                        ? Math.Min(StepRemainingSeconds, planned)
                        : Math.Max(0, planned - elapsed);
                    remaining += Math.Max(0, stepRemaining);
                    break;
                }
            }
        }
        return remaining;
    }
}
