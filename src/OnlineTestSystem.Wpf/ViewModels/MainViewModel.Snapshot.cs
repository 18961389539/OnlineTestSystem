using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的快照刷新与本地化部分（partial 拆分，主文件为 MainViewModel.cs）。
/// </summary>
public partial class MainViewModel
{
    // ── 快照合并与变更检测（高频帧不重复做格式化/重算）───────────────────
    private readonly object _snapshotFrameGate = new();
    private TestSnapshot? _pendingSnapshot;
    private LiveSnapshot? _pendingLive;
    private LiveSnapshot? _lastAppliedLiveFrame;
    private int _snapshotDispatchScheduled;
    private int _pendingResultPersistenceReset;
    private int _liveDisplayActive = 1;
    private bool _windowDisplayVisible = true;
    private long _lastAppliedLiveRevision = -1;

    private EnvironmentReading? _lastAppliedEnvironment;
    private ElectricReading? _lastAppliedElectric;
    private double? _lastAppliedLiveFlow;
    private double? _lastAppliedLiveVacuum;
    private long _lastMeterTextSecond = long.MinValue;
    private int _lastAppliedElapsedSeconds = -1;
    private string? _lastAppliedInletLimitStep;
    private JudgementStatus _lastNgStatus = JudgementStatus.NotTested;
    private IReadOnlyList<StepJudgement>? _lastNgJudgements;
    private (int StepIndex, int TotalSteps, int Remaining)? _lastProgressKey;
    private JudgementStatus _lastReleaseOverallStatus = (JudgementStatus)(-1);
    private ResultSaveState _lastReleaseSaveState = (ResultSaveState)(-1);

    internal void OnSnapshotUpdated(TestSnapshot snap)
    {
        bool justStarted = snap.Phase == TestPhase.StartingStep && _lastSnapshotPhase != TestPhase.StartingStep;
        if (justStarted)
        {
            _activeShiftSerialNumber = SerialNumber;
            // 新测试开始即让上一台产品尚未执行的完成态 UI 更新失效，并释放上一台保存状态上下文。
            Interlocked.Increment(ref _testUiBatchId);
            ClearRecordSaveStatus();
            Interlocked.Exchange(ref _pendingResultPersistenceReset, 1);
        }
        bool justCompleted = snap.Phase == TestPhase.Completed && _lastSnapshotPhase != TestPhase.Completed;
        _lastSnapshotPhase = snap.Phase;
        if (justCompleted)
            // 只有真正允许放行才播「合格提示音」；测量 OK 但未保存/模拟/禁止放行不播合格音，避免误导操作工。
            App.PlayResultSound(snap.ReleaseDecision == ReleaseDecision.Allowed);

        lock (_snapshotFrameGate)
            _pendingSnapshot = snap;
        ScheduleSnapshotDrain();
    }

    internal void OnLiveUpdated(LiveSnapshot live)
    {
        // 页面不可见/最小化时引擎已暂停非必要实时帧；这里再兜底一次，避免迟到的帧排队。
        if (Volatile.Read(ref _liveDisplayActive) == 0) return;

        lock (_snapshotFrameGate)
        {
            // 展示内容无变化（电参数、可用性、秒级时间戳、计时都相同）时不重新排队 UI 更新。
            if (_lastAppliedLiveFrame is { } applied && LiveContentEquals(applied, live)) return;
            if (_pendingLive is { } pending)
            {
                if (LiveContentEquals(pending, live)) return;
                if (live.Revision <= pending.Revision) return;
            }
            _pendingLive = live;
        }
        ScheduleSnapshotDrain();
    }

    private static bool LiveContentEquals(in LiveSnapshot a, in LiveSnapshot b)
    {
        if (!a.Electric.Equals(b.Electric)) return false;
        if (a.Flow != b.Flow || a.Vacuum != b.Vacuum) return false;
        if (a.ElapsedSeconds != b.ElapsedSeconds) return false;
        if (a.IsAvailable != b.IsAvailable) return false;
        if (a.UpdatedAt is null) return b.UpdatedAt is null;
        if (b.UpdatedAt is null) return false;
        return a.UpdatedAt.Value.ToUnixTimeSeconds() == b.UpdatedAt.Value.ToUnixTimeSeconds();
    }

    private void MarkLiveApplied(LiveSnapshot live)
    {
        _lastAppliedLiveRevision = live.Revision;
        lock (_snapshotFrameGate)
            _lastAppliedLiveFrame = live with { Revision = 0 };
    }

    internal long AppliedLiveRevision => Volatile.Read(ref _lastAppliedLiveRevision);
    internal bool LiveDisplayActive => Volatile.Read(ref _liveDisplayActive) != 0;

    /// <summary>窗口可见性与当前页面共同决定实时显示是否活跃；隐藏时暂停非必要显示更新。</summary>
    internal void SetWindowDisplayVisible(bool visible)
    {
        if (_windowDisplayVisible == visible) return;
        _windowDisplayVisible = visible;
        UpdateLiveDisplayActive();
    }

    partial void OnCurrentPageChanged(WorkbenchPage value) => UpdateLiveDisplayActive();

    private void UpdateLiveDisplayActive()
    {
        bool active = _windowDisplayVisible && CurrentPage == WorkbenchPage.TestBench;
        int next = active ? 1 : 0;
        if (Interlocked.Exchange(ref _liveDisplayActive, next) == next) return;
        if (!active)
        {
            lock (_snapshotFrameGate)
                _pendingLive = null;
        }
        _engine.SetLiveDisplayActive(active);
    }

    /// <summary>
    /// UI 线程尚未排上时只保留最新一帧（结构一份 + 实时一份），
    /// 避免界面卡顿时 250ms 一拍的 BeginInvoke 积压。
    /// </summary>
    private void ScheduleSnapshotDrain()
    {
        if (Interlocked.Exchange(ref _snapshotDispatchScheduled, 1) == 1) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            Volatile.Write(ref _snapshotDispatchScheduled, 0);
            return;
        }

        dispatcher.BeginInvoke(DrainPendingFrames);
    }

    private void DrainPendingFrames()
    {
        // 先释放排空标记，排空期间到达的新帧会重新排一次，不会漏帧。
        Volatile.Write(ref _snapshotDispatchScheduled, 0);

        TestSnapshot? snap;
        LiveSnapshot? live;
        lock (_snapshotFrameGate)
        {
            snap = _pendingSnapshot;
            _pendingSnapshot = null;
            live = _pendingLive;
            _pendingLive = null;
        }

        if (Interlocked.Exchange(ref _pendingResultPersistenceReset, 0) == 1)
            ResultPersistenceStatus = ResultSaveState.None;

        if (snap is not null)
            ApplySnapshot(snap);

        // 结构快照已携带发布时的实时版本；只有更新的实时帧才覆盖它，避免旧帧回退显示。
        if (live is { } latest && latest.Revision > _lastAppliedLiveRevision)
        {
            ApplyLive(latest);
            MarkLiveApplied(latest);
        }
    }

    private void ApplySnapshot(TestSnapshot snap)
    {
        var previousSnapshot = _lastAppliedSnapshot;
        _lastAppliedSnapshot = snap;
        // 耗时明细的实时秒数：新测试开始清零，其余帧取快照与实时帧的较大值，避免旧值回退。
        if (snap.Phase == TestPhase.StartingStep && previousSnapshot?.Phase != TestPhase.StartingStep)
        {
            _liveElapsedSeconds = 0;
            // 新测试开始清空上一台的实时曲线，避免上一台功率/风量/真空度与本台拼在同一张图上。
            WaveformSamples.Clear();
            _lastAppliedLiveFlow = null;
            _lastAppliedLiveVacuum = null;
        }
        else if (snap.ElapsedSeconds > _liveElapsedSeconds)
            _liveElapsedSeconds = snap.ElapsedSeconds;
        // 必须早于 CurrentPhase 赋值：其变更通知会重算 CanContinueAfterNgHold。
        _canContinueAfterNgHold = snap.CanContinueAfterNgHold;
        IsEmergencyStopActive = snap.IsEmergencyStopActive;
        CurrentPhase = snap.Phase;
        ApplyEnvironment(snap.Environment);
        ApplyInletLimit(snap.InletLimitStep);

        if (!MeasuredFieldEquals(OpenFlow, snap.OpenFlow)) OpenFlow = snap.OpenFlow;
        if (!MeasuredFieldEquals(OpenPower, snap.OpenPower)) OpenPower = snap.OpenPower;
        if (!MeasuredFieldEquals(OpenCurrent, snap.OpenCurrent)) OpenCurrent = snap.OpenCurrent;
        if (!MeasuredFieldEquals(InletPower, snap.InletPower)) InletPower = snap.InletPower;
        if (!MeasuredFieldEquals(InletEfficiency, snap.InletEfficiency)) InletEfficiency = snap.InletEfficiency;
        if (!MeasuredFieldEquals(MaxVacuum, snap.MaxVacuum)) MaxVacuum = snap.MaxVacuum;

        HasLiveMeasurements = snap.OpenFlow.Status != JudgementStatus.NotTested
            || snap.OpenPower.Status != JudgementStatus.NotTested
            || snap.OpenCurrent.Status != JudgementStatus.NotTested
            || snap.InletPower.Status != JudgementStatus.NotTested
            || snap.InletEfficiency.Status != JudgementStatus.NotTested
            || snap.MaxVacuum.Status != JudgementStatus.NotTested
            // 配方只判效率档功率/电流等「无汇总字段」的指标，或处于仅测量模式时，
            // 测量区已经有数值，右栏不应再当作空闲态显示上次测试摘要。
            || snap.StepJudgements.Count > 0
            || snap.StepMeasurements.Count > 0;

        // 中栏按「步骤 × 指标」展示：只从逐项结果列表回填，不再依赖上面六个汇总字段。
        ApplyMeasurementValues(snap);

        OverallDisplay = snap.OverallDisplay;
        CurrentTestVerdict = snap.TestVerdict;
        OverallStatus = snap.OverallStatus;
        ApplyReleaseSnapshot(snap);

        bool wasUnsafe = _isUnsafeState;
        _isUnsafeState = snap.Phase == TestPhase.Unsafe;
        if (wasUnsafe != _isUnsafeState)
        {
            OnPropertyChanged(nameof(OverallVerdictText));
            NotifyOperatorStateChanged();
        }
        if (_isUnsafeState)
        {
            HasHardwareWarning = true;
            if (HardwareWarning != snap.StepMessage) HardwareWarning = snap.StepMessage;
            if (HardwareWarningDetail != snap.StepMessage) HardwareWarningDetail = snap.StepMessage;
        }
        else if (wasUnsafe)
        {
            UpdateHardwareWarning(_lastHardwareErrors);
        }

        string stepMessage = snap.Phase == TestPhase.Completed && !string.IsNullOrEmpty(_completionStepMessage)
            ? _completionStepMessage
            : snap.StepMessage;
        if (StepMessage != stepMessage) StepMessage = stepMessage;
        if (StartBlockReason != snap.StartBlockReason) StartBlockReason = snap.StartBlockReason;
        if (StartBlockReasonCode != snap.StartBlockReasonCode) StartBlockReasonCode = snap.StartBlockReasonCode;
        if (snap.Phase == TestPhase.Completed)
            _completionStepMessage = string.Empty;

        ApplyNgReason(snap);

        IsTesting = snap.Phase is TestPhase.StartingStep
            or TestPhase.WaitingStabilize
            or TestPhase.Sampling
            or TestPhase.SwitchingStep
            or TestPhase.WaitingNgConfirm
            or TestPhase.Finalizing;
        IsWaitingPowerOff = snap.IsWaitingPowerOff;

        if (StepIndex != snap.StepIndex) StepIndex = snap.StepIndex;
        if (TotalSteps != snap.TotalSteps) TotalSteps = snap.TotalSteps;
        if (StepRemainingSeconds != snap.StepRemainingSeconds) StepRemainingSeconds = snap.StepRemainingSeconds;
        HasProgress = IsTesting && snap.TotalSteps > 0;
        OverallProgress = HasProgress
            ? ((snap.StepIndex - 1) + snap.StepProgress) / snap.TotalSteps
            // 流程已结束：合并后的进度条常驻显示，完成态应显示 100% 而不是回到 0%
            : snap.OverallStatus is JudgementStatus.Ok or JudgementStatus.Ng ? 1 : 0;
        ApplyProgressText(snap);

        RefreshWorkflowSteps(snap.StepIndex, snap.Phase, snap.OverallStatus);

        if (snap.LiveRevision >= _lastAppliedLiveRevision)
        {
            var snapLive = new LiveSnapshot(
                snap.LiveElectric,
                snap.LiveElectricUpdatedAt,
                snap.ElapsedSeconds,
                snap.IsLiveElectricAvailable,
                snap.LiveRevision,
                snap.LiveFlow,
                snap.LiveVacuum);
            ApplyLive(snapLive);
            MarkLiveApplied(snapLive);
        }
    }

    private static bool MeasuredFieldEquals(MeasuredField current, MeasuredField next)
        => ReferenceEquals(current, next)
           || (current.Status == next.Status && current.RawValue.Equals(next.RawValue));

    private void ApplyEnvironment(EnvironmentReading env)
    {
        if (_lastAppliedEnvironment is { } last && last.Equals(env)) return;
        _lastAppliedEnvironment = env;

        string temperature = env.Temperature.ToString("0.0");
        if (TemperatureText != temperature) TemperatureText = temperature;
        string humidity = env.Humidity.ToString("0.0");
        if (HumidityText != humidity) HumidityText = humidity;
        string pressure = env.AtmosphericPressure.ToString("0.0");
        if (PressureText != pressure) PressureText = pressure;

        // 默认值/混合值参与计算时在环境条直接警示，避免操作员把默认环境当成实测。
        bool envFallback = env.Quality is EnvironmentDataQuality.Default
                or EnvironmentDataQuality.Mixed or EnvironmentDataQuality.Invalid
            || !string.IsNullOrWhiteSpace(env.FallbackFields);
        if (IsEnvironmentFallback != envFallback) IsEnvironmentFallback = envFallback;
        // 原因码（SensorNotConfigured 等）只留在快照/日志/诊断里；界面显示本地化短语，
        // 未知原因码回退到质量等级文案，绝不把内部英文码直接拼给操作员。
        string hint = envFallback
            ? Loc.F("TxtEnvFallbackActive", "默认环境值参与计算（{0}）",
                EnvironmentReasonText.ForFallbackHint(env.FallbackReason, env.Quality))
            : string.Empty;
        if (EnvironmentQualityHint != hint) EnvironmentQualityHint = hint;
    }

    private void ApplyInletLimit(string step)
    {
        if (string.IsNullOrEmpty(step)) return;
        if (string.Equals(_lastAppliedInletLimitStep, step, StringComparison.Ordinal)) return;
        _lastAppliedInletLimitStep = step;
        ApplyInletLimits(ActiveModel.GetStepLimit(step));
    }

    private void ApplyNgReason(TestSnapshot snap)
    {
        if (snap.OverallStatus != JudgementStatus.Ng)
        {
            _lastNgStatus = snap.OverallStatus;
            _lastNgJudgements = null;
            if (NgReasonText.Length > 0) NgReasonText = string.Empty;
            return;
        }

        // 判定列表引用未变就不必重新拼接超差项文案。
        if (_lastNgStatus == JudgementStatus.Ng && ReferenceEquals(_lastNgJudgements, snap.StepJudgements))
            return;

        _lastNgStatus = snap.OverallStatus;
        _lastNgJudgements = snap.StepJudgements;
        string text = BuildNgReasonText(snap);
        if (NgReasonText != text) NgReasonText = text;
    }

    private void ApplyProgressText(TestSnapshot snap)
    {
        var key = (snap.StepIndex, snap.TotalSteps, snap.StepRemainingSeconds);
        if (_lastProgressKey == key) return;
        _lastProgressKey = key;
        string text = BuildProgressText(snap);
        if (ProgressText != text) ProgressText = text;
    }

    /// <summary>应用高频实时量：原始值没变就不格式化字符串、不赋值、不重算硬件连接状态。</summary>
    private void ApplyLive(LiveSnapshot live)
    {
        bool electricChanged = _lastAppliedElectric is not { } lastElectric || !lastElectric.Equals(live.Electric);
        bool flowVacuumChanged = _lastAppliedLiveFlow != live.Flow || _lastAppliedLiveVacuum != live.Vacuum;
        if (electricChanged)
        {
            _lastAppliedElectric = live.Electric;
            string voltage = live.Electric.Voltage.ToString("0.00");
            if (RtVoltage != voltage) RtVoltage = voltage;
            string current = live.Electric.Current.ToString("0.00");
            if (RtCurrent != current) RtCurrent = current;
            string power = live.Electric.Power.ToString("0.00");
            if (RtPower != power) RtPower = power;
            string frequency = live.Electric.Frequency.ToString("0");
            if (RtFrequency != frequency) RtFrequency = frequency;
        }

        // 电参数或风量/真空度任一变化都要追加一个波形点：采样阶段电参数可能短暂不变而压力在变。
        if (electricChanged || flowVacuumChanged)
        {
            _lastAppliedLiveFlow = live.Flow;
            _lastAppliedLiveVacuum = live.Vacuum;
            AppendWaveformSample(live.Electric, live.Flow, live.Vacuum);
        }

        if (live.ElapsedSeconds != _lastAppliedElapsedSeconds)
        {
            _lastAppliedElapsedSeconds = live.ElapsedSeconds;
            string elapsed = live.ElapsedSeconds.ToString();
            if (TestTimeText != elapsed) TestTimeText = elapsed;
            OnLiveElapsedUpdated(live.ElapsedSeconds);
        }

        if (live.UpdatedAt is DateTimeOffset updatedAt)
        {
            _lastMeterUpdatedAt = updatedAt;
            // 文案只精确到秒：同一秒内的多拍实时帧不重复格式化与本地化。
            long second = updatedAt.ToUnixTimeSeconds();
            if (second != _lastMeterTextSecond)
            {
                _lastMeterTextSecond = second;
                string meterText = Loc.F(
                    "TxtLastMeterUpdate",
                    "Meter updated {0}",
                    updatedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                if (LastMeterUpdateText != meterText) LastMeterUpdateText = meterText;
            }
        }

        if (IsLiveElectricAvailable != live.IsAvailable)
        {
            IsLiveElectricAvailable = live.IsAvailable;
            UpdateHardwareConnectionStatus();
        }
    }

    private void AppendWaveformSample(ElectricReading reading, double? flow, double? vacuum)
    {
        if (WaveformSamples.Count >= MaxWaveformPoints)
            WaveformSamples.RemoveAt(0);
        WaveformSamples.Add(new WaveformSample(reading.Power, flow, vacuum));
    }

    /// <summary>语言切换后重算由 C# 拼接的状态文案（顶栏连接状态、流程步骤标题）。</summary>
    public void RefreshLocalizedText(string? language = null)
    {
        // 从系统设置页切换语言时 RuntimeSettings 可能还是旧值，用实际生效的语言回写，
        // 保证顶栏标签和下一次“循环切换”不会跳错。
        if (!string.IsNullOrWhiteSpace(language))
            RuntimeSettings.Language = language;
        CurrentLanguageLabel = LanguageLabel(RuntimeSettings.Language);

        UpdateHardwareWarning(_lastHardwareErrors);

        // 语言切换后所有本地化派生文案缓存都要失效重算，否则会停在旧语言。
        _lastAppliedEnvironment = null;
        ApplyEnvironment(_engine.CurrentSnapshot.Environment);
        _lastProgressKey = null;
        ApplyProgressText(_engine.CurrentSnapshot);
        _lastNgStatus = JudgementStatus.NotTested;
        _lastNgJudgements = null;
        ApplyNgReason(_engine.CurrentSnapshot);

        LastMeterUpdateText = _lastMeterUpdatedAt is DateTimeOffset t
            ? Loc.F("TxtLastMeterUpdate", "Meter updated {0}", t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))
            : Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateLastTestFromRecord(_lastTestRecord);
        _engine.RefreshLocalizedWaitingMessage();
        RefreshWorkflowSteps(StepIndex, _engine.CurrentSnapshot.Phase, OverallStatus);
        // 测量行的步骤分组标题与指标名来自界面资源：语言切换后整组重建并回填当前数值。
        RebuildMeasurementRows();
        ApplyMeasurementValues(_lastAppliedSnapshot);
        OnPropertyChanged(nameof(OverallDisplay));
        OnPropertyChanged(nameof(OverallVerdictText));
        RefreshReleaseLocalization();
        NotifyOperatorStateChanged();
    }

    partial void OnBarcodeInputChanged(string value)
    {
        IsBarcodeConfirmed = false;
        NotifyOperatorStateChanged();
    }
    partial void OnIsWaitingPowerOffChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnRtCurrentChanged(string value)
    {
        if (IsWaitingPowerOff)
            NotifyOperatorStateChanged();
    }
    partial void OnUseBarcodeChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnIsTestingChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnCurrentPhaseChanged(TestPhase value) => NotifyOperatorStateChanged();
    partial void OnOverallStatusChanged(JudgementStatus value) => NotifyOperatorStateChanged();
    partial void OnStepMessageChanged(string value) => NotifyOperatorStateChanged();
    partial void OnStartBlockReasonChanged(string value) => NotifyOperatorStateChanged();
    partial void OnStepIndexChanged(int value) => NotifyOperatorStateChanged();
    partial void OnTotalStepsChanged(int value) => NotifyOperatorStateChanged();
    partial void OnStepRemainingSecondsChanged(int value) => NotifyOperatorStateChanged();
    partial void OnProgressTextChanged(string value) => NotifyOperatorStateChanged();
    partial void OnOverallProgressChanged(double value) => NotifyOperatorStateChanged();
    partial void OnResultPersistenceStatusChanged(ResultSaveState value)
    {
        OnPropertyChanged(nameof(DataSaveStatusText));
        NotifyOperatorStateChanged();
    }
    partial void OnRecordSaveErrorChanged(string value) => NotifyOperatorStateChanged();
    partial void OnHasHardwareWarningChanged(bool value) => NotifyOperatorStateChanged();
    partial void OnHardwareWarningChanged(string value) => NotifyOperatorStateChanged();

    partial void OnIsManualTestModeChanged(bool value)
    {
        _engine.ManualTestMode = value;
        // 手动模式忽略电表离线告警；切回自动时恢复显示。
        UpdateHardwareWarning(_lastHardwareErrors);
        RefreshReadiness();
        NotifyOperatorStateChanged();
        Log.Information("Test mode switched: {Mode}", value ? "Manual" : "Auto");
    }

    private void NotifyOperatorStateChanged()
    {
        OnPropertyChanged(nameof(IsNgHoldPending));
        OnPropertyChanged(nameof(CanContinueAfterNgHold));
        OnPropertyChanged(nameof(IsAutoTestMode));
        OnPropertyChanged(nameof(CanChangeTestMode));
        OnPropertyChanged(nameof(HasBarcode));
        OnPropertyChanged(nameof(ShowBarcodeSection));
        OnPropertyChanged(nameof(ShowResultPersistenceStatus));
        OnPropertyChanged(nameof(ShowIdleWorkflowGuidance));
        OnPropertyChanged(nameof(ShowStartTestButton));
        OnPropertyChanged(nameof(CanStartTest));
        OnPropertyChanged(nameof(IsOperatorActionCompact));
        OnPropertyChanged(nameof(OperatorActionTone));
        OnPropertyChanged(nameof(OperatorActionStateText));
        OnPropertyChanged(nameof(OperatorActionTitle));
        OnPropertyChanged(nameof(OperatorActionDetail));
        OnPropertyChanged(nameof(OperatorActionProgressText));
        OnPropertyChanged(nameof(BarcodeStatusText));
        OnPropertyChanged(nameof(ResultPersistenceText));
    }

    public void RefreshWorkflowSteps(int activeStepIndex, TestPhase phase, JudgementStatus overallStatus)
    {
        // 必须跟引擎同源：引擎按 EffectiveStepOrder 跑，主页面若还按写死的
        // 全开→效率1→效率2→效率3→全堵 显示，自定义顺序时进度会指错步骤。
        var stepIds = ActiveModel.EffectiveStepOrder
            .Where(ActiveModel.IsStepEnabled)
            .ToList();
        var defs = stepIds.Select(StepDisplayName).ToList();

        WorkflowSummaryText = string.Join("  →  ", defs);

        if (defs.Count == 0)
        {
            WorkflowSteps.Clear();
            UpdateEmptyDurationSummary();
            return;
        }

        var states = new string[defs.Count];
        for (int i = 0; i < defs.Count; i++)
        {
            int num = i + 1;
            if (phase is TestPhase.Failed or TestPhase.Unsafe or TestPhase.WaitingNgConfirm)
            {
                states[i] = num < activeStepIndex ? "Done" : num == activeStepIndex ? "Failed" : "Pending";
            }
            else if (phase == TestPhase.Completed || overallStatus != JudgementStatus.NotTested && activeStepIndex >= defs.Count && !IsTesting)
            {
                // 中途「结束判 NG」时后续步骤从未执行，必须保持 Pending，不能误标为 Done。
                states[i] = overallStatus == JudgementStatus.Ng && num == activeStepIndex
                    ? "Failed"
                    : activeStepIndex < defs.Count && num > activeStepIndex
                        ? "Pending"
                        : "Done";
            }
            else if (IsTesting && activeStepIndex > 0)
            {
                states[i] = num < activeStepIndex ? "Done" : num == activeStepIndex ? "Active" : "Pending";
            }
            else
            {
                states[i] = "Pending";
            }
        }

        var next = BuildWorkflowStepItems(stepIds, defs, states, phase);

        if (WorkflowSteps.Count == next.Count)
        {
            // 测试中每秒只更新当前步骤的耗时/摘要，原位替换变化项，避免整表 Clear/Add 造成滚动位置跳动。
            for (int i = 0; i < next.Count; i++)
            {
                if (WorkflowSteps[i] != next[i]) WorkflowSteps[i] = next[i];
            }
            return;
        }

        WorkflowSteps.Clear();
        foreach (var item in next)
            WorkflowSteps.Add(item);
    }

    /// <summary>步骤进度文案：第几步/共几步 + 当前步骤剩余秒数。</summary>
    private static string BuildProgressText(TestSnapshot snap)
    {
        if (snap.TotalSteps <= 0 || snap.StepIndex <= 0) return string.Empty;

        string label = Loc.F("ProgressStep", "Step {0}/{1}", snap.StepIndex, snap.TotalSteps);
        return snap.StepRemainingSeconds > 0
            ? Loc.F("ProgressWithRemaining", "{0} · {1}s left", label, snap.StepRemainingSeconds)
            : label;
    }

    /// <summary>
    /// 汇总所有超差项：步骤 + 项目名 + 实测值 + 上下限 + 超差方向。
    /// 数据源是引擎的逐项判定结果，因此「效率 2 的功率超差」这类没有汇总行的项也能列出来。
    /// </summary>
    private string BuildNgReasonText(TestSnapshot snap)
    {
        if (snap.OverallStatus != JudgementStatus.Ng) return string.Empty;

        var sb = new StringBuilder();
        foreach (var j in snap.StepJudgements)
        {
            if (!j.IsNg) continue;
            if (sb.Length > 0) sb.Append('\n');

            string direction = j.Value > j.Hi
                ? Loc.T("NgAboveLimit", "↑ above")
                : j.Value < j.Lo
                    ? Loc.T("NgBelowLimit", "↓ below")
                    : string.Empty;

            sb.Append(Loc.F("NgReasonLine", "{0} {1}: {2} ({3}~{4})",
                $"{StepDisplayName(j.Step)}·{JudgeItemDisplayName(j.ItemKey)}",
                direction,
                j.Value.ToString("0.##"),
                j.Lo.ToString("0.##"),
                j.Hi.ToString("0.##")));
        }
        return sb.ToString();
    }

    private static string StepDisplayName(string step) => step switch
    {
        TestSteps.Open => Loc.T("ChkFullOpenTest", "Full Open Test"),
        TestSteps.Eta1 => Loc.T("ChkEffTest1", "Efficiency Test 1"),
        TestSteps.Eta2 => Loc.T("ChkEffTest2", "Efficiency Test 2"),
        TestSteps.Eta3 => Loc.T("ChkEffTest3", "Efficiency Test 3"),
        _ => Loc.T("ChkFullClosedVac", "Full Closed Test")
    };

    private static string JudgeItemDisplayName(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => Loc.T("LblInputPower", "Input power"),
        JudgeItemKeys.Current => Loc.T("LblOpenCurrent", "Open current"),
        JudgeItemKeys.Flow => Loc.T("LblBlastAirVolume", "Blast air volume"),
        JudgeItemKeys.Vacuum => Loc.T("LblMaxVacuum", "Full Closed Vacuum"),
        JudgeItemKeys.InletPower => Loc.T("LblInletPower", "Inlet power"),
        JudgeItemKeys.InletEfficiency => Loc.T("LblInletEfficiency", "Inlet efficiency"),
        _ => itemKey
    };
}
