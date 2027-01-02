using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的步骤耗时明细（partial 拆分）：记录每个启用步骤的计划时长、实际耗时与稳定模式，
/// 随 <see cref="TestSnapshot.StepTimings"/> 发布给界面。所有共享状态用不可变数组 + Volatile 读写，
/// 保证监控/急停线程在任意时刻发布快照都能读到一致的明细。
/// </summary>
public sealed partial class TestEngine
{
    private StepTimingInfo[] _stepTimings = Array.Empty<StepTimingInfo>();
    private long _currentStepStartedUtcTicks;

    /// <summary>新测试开始时按当前配方重建各步骤的计划时长，并清空上一台的实际耗时。</summary>
    private void ResetStepTimings()
    {
        var steps = _model.EffectiveStepOrder.Where(_model.IsStepEnabled).ToList();
        var timings = new StepTimingInfo[steps.Count];
        for (int i = 0; i < steps.Count; i++)
        {
            string step = steps[i];
            timings[i] = new StepTimingInfo(
                step,
                i + 1,
                TestSteps.Duration(_model, step),
                StartOffsetMs: 0,
                ElapsedMs: 0,
                IsActive: false,
                IsCompleted: false,
                StabilityMode: string.Empty,
                StabilityTimedOut: false);
        }
        Volatile.Write(ref _stepTimings, timings);
        Volatile.Write(ref _currentStepStartedUtcTicks, 0L);
    }

    /// <summary>步骤开始：标记为进行中，并记录相对整轮测试起点的起始毫秒，供界面计算实时步骤耗时。</summary>
    private void BeginStepTiming(string step, int order, DateTime startedUtc)
    {
        long startOffsetMs = _currentTestStartedUtc == default
            ? 0
            : (long)Math.Max(0, (startedUtc - _currentTestStartedUtc).TotalMilliseconds);
        var timings = Volatile.Read(ref _stepTimings);
        for (int i = 0; i < timings.Length; i++)
        {
            if (timings[i].Order != order) continue;
            var copy = (StepTimingInfo[])timings.Clone();
            copy[i] = copy[i] with
            {
                Step = step,
                StartOffsetMs = startOffsetMs,
                ElapsedMs = 0,
                IsActive = true,
                IsCompleted = false
            };
            Volatile.Write(ref _stepTimings, copy);
            break;
        }
        Volatile.Write(ref _currentStepStartedUtcTicks, startedUtc.Ticks);
    }

    /// <summary>步骤结束（无论成功失败）：写入实际耗时、稳定模式与超时标记。</summary>
    private void CompleteStepTiming(
        string step,
        int order,
        DateTime startedUtc,
        DateTime endedUtc,
        StepStabilityResult? stability)
    {
        long durationMs = (long)Math.Max(0, (endedUtc - startedUtc).TotalMilliseconds);
        var timings = Volatile.Read(ref _stepTimings);
        for (int i = 0; i < timings.Length; i++)
        {
            if (timings[i].Order != order) continue;
            var copy = (StepTimingInfo[])timings.Clone();
            copy[i] = copy[i] with
            {
                Step = step,
                ElapsedMs = durationMs,
                IsActive = false,
                IsCompleted = true,
                StabilityMode = stability?.Mode ?? string.Empty,
                StabilityTimedOut = stability?.TimedOut ?? false
            };
            Volatile.Write(ref _stepTimings, copy);
            break;
        }
        Volatile.Write(ref _currentStepStartedUtcTicks, 0L);
    }

    /// <summary>发布快照时取当前明细，并把进行中步骤的耗时推进到当前时刻。</summary>
    private IReadOnlyList<StepTimingInfo> BuildStepTimingsForSnapshot()
    {
        var timings = Volatile.Read(ref _stepTimings);
        if (timings.Length == 0) return Array.Empty<StepTimingInfo>();

        long startedTicks = Volatile.Read(ref _currentStepStartedUtcTicks);
        if (startedTicks == 0) return timings;

        long elapsedMs = (long)Math.Max(0, (DateTime.UtcNow.Ticks - startedTicks) / TimeSpan.TicksPerMillisecond);
        for (int i = 0; i < timings.Length; i++)
        {
            if (!timings[i].IsActive) continue;
            if (elapsedMs <= timings[i].ElapsedMs) return timings;
            var copy = (StepTimingInfo[])timings.Clone();
            copy[i] = copy[i] with { ElapsedMs = elapsedMs };
            return copy;
        }
        return timings;
    }
}
