using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 一次测试序列中单个步骤可访问的上下文。步骤通过这里读写共享状态、采样和硬件通道，
/// 不再直接依赖 <see cref="TestEngine"/> 的私有字段，便于独立开发和注册新步骤。
/// </summary>
/// <summary>一个步骤的采样汇总：平均值 + 各点压力 + 最后一拍原始瞬时电压（旧版 TestVolt 口径）。</summary>
public readonly record struct CollectedSamples(
    ElectricReading AvgElectric,
    List<double> Pressures,
    double LastVoltage);

public sealed class TestContext
{
    public required VacuumModelSetting Model { get; init; }
    public required CalibrationProfile Calibration { get; init; }
    public required EnvironmentReading Environment { get; init; }
    public required TestRecord Record { get; init; }
    public required IoChannelMapping IoMap { get; init; }
    public required DateTime StartedAt { get; init; }
    public required int TotalSteps { get; init; }

    /// <summary>本次测试的全局试验电压（V，旧版 RATEVOLTAGE）；计算 VrvVm 的分子。</summary>
    public double TestVoltage { get; init; } = 220;

    /// <summary>当前步骤序号（1-based），由引擎在调用步骤前设置。</summary>
    public int StepIndex { get; internal set; }

    /// <summary>当前步骤标识（Open/Eta1/Eta2/Eta3/Vac），由引擎在调用步骤前设置，供采样点打标。</summary>
    public string CurrentStepId { get; internal set; } = string.Empty;

    public List<StepJudgement> Judgements { get; } = new();

    /// <summary>本次测试已执行步骤逐项测得的原始数值（含未参与判定的指标）。</summary>
    public List<StepMeasurement> Measurements { get; } = new();

    /// <summary>效率档中吸入功率最大的一次（界面「吸入功率/效率」显示的就是它）。</summary>
    public double ExportP { get; set; }
    public double ExportEta { get; set; }
    public string ExportStep { get; set; } = string.Empty;

    /// <summary>各效率档中空气瓦特的最大值（美标 ASTM F558）。</summary>
    public double ExportAirWatts { get; set; }

    /// <summary>供标定页 What-If 预览使用的最近一次全开原始读数。</summary>
    public CalibrationRawSample? LastRawSample { get; set; }

    /// <summary>多孔全曲线各步骤测得的曲线点（孔径/风量/吸入功率/效率），测试结束统一算最大值。</summary>
    public List<LegacyCurvePoint> CurvePoints { get; } = new();

    /// <summary>最近一次采样失败原因，供步骤给出可区分的中止提示。</summary>
    public string? LastSampleFailure => GetLastSampleFailureCore();

    internal Func<TestSnapshot> GetSnapshot { get; init; } = () => new();
    internal Action<TestSnapshot> PublishSnapshot { get; init; } = _ => { };
    internal Func<int, bool, CancellationToken, Task<bool>> SetChannelAsyncCore { get; init; }
        = (_, _, _) => Task.FromResult(false);
    internal Func<string, int, DateTime, CancellationToken, Task<bool>> WaitPhaseAsyncCore { get; init; }
        = (_, _, _, _) => Task.FromResult(false);
    internal Func<string, int, double, bool, CancellationToken, Task<CollectedSamples?>>
        CollectSamplesAsyncCore { get; init; } = (_, _, _, _, _) => Task.FromResult<CollectedSamples?>(null);
    internal Func<string, string, string> LocalizeCore { get; init; } = (_, fallback) => fallback;
    internal Action<string> LogCore { get; init; } = _ => { };
    internal Func<string?> GetLastSampleFailureCore { get; init; } = () => null;

    public TestSnapshot CurrentSnapshot => GetSnapshot();

    public void Publish(TestSnapshot snapshot) => PublishSnapshot(snapshot);

    public string L(string key, string fallback) => LocalizeCore(key, fallback);

    public void LogMessage(string message) => LogCore(message);

    public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct)
        => SetChannelAsyncCore(channel, on, ct);

    /// <summary>按步骤标识设置继电器通道，与预演执行计划共用同一份通道表。</summary>
    public async Task<bool> ApplyStepChannelsAsync(string step, CancellationToken ct)
    {
        foreach (var (channel, on) in TestSteps.Channels(step, Model, IoMap))
        {
            if (!await SetChannelAsync(channel, on, ct)) return false;
        }
        return true;
    }

    public Task<bool> WaitPhaseAsync(string label, int targetSeconds, CancellationToken ct)
        => WaitPhaseAsyncCore(label, targetSeconds, StartedAt, ct);

    public Task<CollectedSamples?> CollectSamplesAsync(
        int count, double shutHFactor, bool applyShutH, CancellationToken ct)
        => CollectSamplesAsyncCore(CurrentStepId, count, shutHFactor, applyShutH, ct);

    public JudgementStatus Judge(string step, string itemKey, double value, double lo, double hi)
        => Model.MeasurementOnlyMode
            ? JudgementStatus.NotTested
            : TestEngine.Judge(Judgements, step, itemKey, value, lo, hi);

    public JudgementStatus JudgeIf(ModelStepLimit limits, string itemKey, double value, double lo, double hi)
        => Model.MeasurementOnlyMode
            ? JudgementStatus.NotTested
            : TestEngine.JudgeIf(Judgements, limits, itemKey, value, lo, hi);

    public JudgementStatus FlagIf(ModelStepLimit limits, string itemKey, double value, double lo, double hi)
        => Model.MeasurementOnlyMode
            ? JudgementStatus.NotTested
            : TestEngine.FlagIf(limits, itemKey, value, lo, hi);
}
