using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 一次自适应稳定等待的会话：维护滑动窗口并统计连续稳定窗口数。
/// 引擎与离线仿真/单测共用同一套判定，避免「测试通过但现场逻辑不同」。
/// </summary>
public sealed class AdaptiveStabilitySession
{
    private readonly StabilityAnalyzer _analyzer;
    private readonly StabilityOptions _options;
    private int _consecutiveStableWindows;

    public AdaptiveStabilitySession(StabilityOptions options, double? referenceVoltage = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _analyzer = new StabilityAnalyzer(options, referenceVoltage);
    }

    public StabilityOptions Options => _options;
    public int SampleCount => _analyzer.SampleCount;
    public int WindowCount => _analyzer.WindowCount;
    public bool HasFullWindow => _analyzer.HasFullWindow;
    public int ConsecutiveStableWindows => _consecutiveStableWindows;
    public StabilityEvaluation? LastEvaluation { get; private set; }

    /// <summary>当前是否已达到连续稳定窗口要求（不含最小等待时间判断，由调用方结合时间判断）。</summary>
    public bool IsStable
        => LastEvaluation is { IsStable: true }
           && _consecutiveStableWindows >= _options.StableWindows;

    public void AddSample(StabilitySample sample)
    {
        _analyzer.AddSample(sample);
        if (!_analyzer.TryEvaluate(out var evaluation)) return;

        LastEvaluation = evaluation;
        _consecutiveStableWindows = evaluation.IsStable ? _consecutiveStableWindows + 1 : 0;
    }

    public void Reset()
    {
        _analyzer.Reset();
        _consecutiveStableWindows = 0;
        LastEvaluation = null;
    }
}
