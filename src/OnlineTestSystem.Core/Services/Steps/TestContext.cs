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

    /// <summary>配方额定电压（V，标准 7.3.7.5 的 Vrv）；电压修正比 (Vrv/Vm) 的分子。</summary>
    public double RatedVoltage { get; init; } = 220;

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
    internal Func<IReadOnlyList<(int Channel, bool On)>, CancellationToken, Task<bool>>? SetChannelsAsyncCore { get; init; }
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

    /// <summary>
    /// 当前已知的堵孔气缸输出状态（通道 → 电平）。开测初始化把四路气缸全部缩回后由引擎标记为 false，
    /// 之后每步只下发与本步目标不同的通道；任一写入失败即整批视为失败，当前步骤中止。
    /// </summary>
    private readonly Dictionary<int, bool> _knownCylinderStates = new();

    /// <summary>开测初始化/NG 恢复确认四路堵孔气缸已全部缩回：同步已知状态，避免下一步重复写回缩回电平。</summary>
    public void MarkCylindersRetracted()
    {
        _knownCylinderStates[IoMap.OpenCylinder] = false;
        _knownCylinderStates[IoMap.EtaCylinder] = false;
        _knownCylinderStates[IoMap.EtaCylinder2] = false;
        _knownCylinderStates[IoMap.EtaCylinder3] = false;
    }

    /// <summary>
    /// 按步骤标识设置继电器通道，与预演执行计划共用同一份通道表。
    /// 只写与当前已知状态不同的通道（首次调用且未标记安全复位时全写，保证独立使用 TestContext 时行为不变）；
    /// 改动通道通过批量接口一次下发，减少逐路串口往返和气缸无谓伸缩。
    /// </summary>
    public async Task<bool> ApplyStepChannelsAsync(string step, CancellationToken ct)
    {
        var changed = new List<(int Channel, bool On)>(4);
        foreach (var (channel, on) in TestSteps.Channels(step, Model, IoMap))
        {
            if (_knownCylinderStates.TryGetValue(channel, out bool known) && known == on) continue;
            changed.Add((channel, on));
        }
        if (changed.Count == 0) return true;

        bool ok;
        if (SetChannelsAsyncCore != null)
        {
            ok = await SetChannelsAsyncCore(changed, ct);
        }
        else
        {
            ok = true;
            foreach (var (channel, on) in changed)
            {
                if (!await SetChannelAsync(channel, on, ct)) ok = false;
            }
        }
        if (!ok) return false;

        foreach (var (channel, on) in changed)
            _knownCylinderStates[channel] = on;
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
