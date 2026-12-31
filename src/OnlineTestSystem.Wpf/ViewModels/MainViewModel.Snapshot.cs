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
    private long _lastMeterTextSecond = long.MinValue;
    private int _lastAppliedElapsedSeconds = -1;
    private string? _lastAppliedInletLimitStep;
    private JudgementStatus _lastNgStatus = JudgementStatus.NotTested;
    private IReadOnlyList<StepJudgement>? _lastNgJudgements;
    private (int StepIndex, int TotalSteps, int Remaining)? _lastProgressKey;
    private (int StepIndex, TestPhase Phase, JudgementStatus Status, bool IsTesting)? _lastWorkflowKey;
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
            || snap.MaxVacuum.Status != JudgementStatus.NotTested;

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
                snap.LiveRevision);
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
        string hint = envFallback
            ? Loc.F("TxtEnvFallbackActive", "默认环境值参与计算（{0}）",
                string.IsNullOrWhiteSpace(env.FallbackReason)
                    ? env.Quality.ToString()
                    : env.FallbackReason)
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
        if (_lastAppliedElectric is not { } lastElectric || !lastElectric.Equals(live.Electric))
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
            AppendWaveformSample(live.Electric);
        }

        if (live.ElapsedSeconds != _lastAppliedElapsedSeconds)
        {
            _lastAppliedElapsedSeconds = live.ElapsedSeconds;
            string elapsed = live.ElapsedSeconds.ToString();
            if (TestTimeText != elapsed) TestTimeText = elapsed;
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

    private void AppendWaveformSample(ElectricReading reading)
    {
        if (WaveformSamples.Count >= MaxWaveformPoints)
            WaveformSamples.RemoveAt(0);
        WaveformSamples.Add(new WaveformSample(reading.Power, reading.Current));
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
        _lastWorkflowKey = null;
        RefreshWorkflowSteps(StepIndex, _engine.CurrentSnapshot.Phase, OverallStatus);
        OnPropertyChanged(nameof(OverallDisplay));
        OnPropertyChanged(nameof(OverallVerdictText));
        RefreshReleaseLocalization();
        NotifyOperatorStateChanged();
        RefreshSessionInfo();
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
    partial void OnIsMockModeChanged(bool value) => NotifyOperatorStateChanged();

    private void NotifyOperatorStateChanged()
    {
        OnPropertyChanged(nameof(HasBarcode));
        OnPropertyChanged(nameof(ShowBarcodeSection));
        OnPropertyChanged(nameof(ShowResultPersistenceStatus));
        OnPropertyChanged(nameof(ShowIdleWorkflowGuidance));
        OnPropertyChanged(nameof(OperatorActionTone));
        OnPropertyChanged(nameof(OperatorActionStateText));
        OnPropertyChanged(nameof(OperatorActionTitle));
        OnPropertyChanged(nameof(OperatorActionDetail));
        OnPropertyChanged(nameof(OperatorActionProgressText));
        OnPropertyChanged(nameof(BarcodeStatusText));
        OnPropertyChanged(nameof(ResultPersistenceText));
    }

    /// <summary>会话变化（登录/切换/锁定）后刷新顶栏用户信息与管理员标记。</summary>
    public void RefreshSessionInfo()
    {
        if (_session == null)
        {
            SessionUserText = Loc.T("RoleOperator", "Operator");
            SessionRoleText = string.Empty;
            IsSessionLocked = false;
            OnPropertyChanged(nameof(SessionUserText));
            OnPropertyChanged(nameof(SessionRoleText));
            OnPropertyChanged(nameof(IsSessionLocked));
            return;
        }

        string roleLabel = RoleLabel(_session.Role);
        string display = _session.IsAuthenticated ? _session.DisplayName : Loc.T("RoleOperator", "Operator");

        // 显示名与角色名相同时（例如播种的 admin）改用账号名，避免顶栏出现「Administrator · Administrator」
        SessionUserText = _session.IsAuthenticated
                          && string.Equals(display, roleLabel, StringComparison.OrdinalIgnoreCase)
            ? _session.UserName
            : display;
        SessionRoleText = roleLabel;
        IsSessionLocked = _session.IsLocked;
        IsAdminUnlocked = _session.Has(AppPermission.EditSystemSettings);

        OnPropertyChanged(nameof(SessionUserText));
        OnPropertyChanged(nameof(SessionRoleText));
        OnPropertyChanged(nameof(IsSessionLocked));
        NotifyRoleVisibilityChanged();
    }

    private void NotifyRoleVisibilityChanged()
    {
        OnPropertyChanged(nameof(CanAccessTestBenchPage));
        OnPropertyChanged(nameof(CanAccessHistoryPage));
        OnPropertyChanged(nameof(CanAccessModelSettingsPage));
        OnPropertyChanged(nameof(CanAccessCalibrationDebugPage));
        OnPropertyChanged(nameof(CanAccessSystemSettingsPage));
        OnPropertyChanged(nameof(CanAccessDeviceOpsPage));
        OnPropertyChanged(nameof(CanAccessDatabaseMaintenancePage));
        OnPropertyChanged(nameof(CanAccessQualityPage));
        OnPropertyChanged(nameof(CanAccessUsersAuditPage));
        OnPropertyChanged(nameof(ShowResetStatsButton));
        OnPropertyChanged(nameof(CanPrintLastLabel));
        OnPropertyChanged(nameof(CanViewLastDetail));
    }

    private static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Administrator => Loc.T("RoleAdministrator", "Administrator"),
        UserRole.Inspector => Loc.T("RoleInspector", "Inspector"),
        _ => Loc.T("RoleOperator", "Operator")
    };

    public void RefreshWorkflowSteps(int activeStepIndex, TestPhase phase, JudgementStatus overallStatus)
    {
        // 输入没变就不必重建步骤列表（Select/ToList/比较都是每帧的固定开销）。
        var key = (activeStepIndex, phase, overallStatus, IsTesting);
        if (_lastWorkflowKey == key) return;
        _lastWorkflowKey = key;

        // 必须跟引擎同源：引擎按 EffectiveStepOrder 跑，主页面若还按写死的
        // 全开→效率1→效率2→效率3→全堵 显示，自定义顺序时进度会指错步骤。
        var defs = ActiveModel.EffectiveStepOrder
            .Where(ActiveModel.IsStepEnabled)
            .Select(StepDisplayName)
            .ToList();

        WorkflowSummaryText = string.Join("  →  ", defs);

        if (defs.Count == 0)
        {
            WorkflowSteps.Clear();
            return;
        }

        var next = new List<WorkflowStepItem>(defs.Count);
        for (int i = 0; i < defs.Count; i++)
        {
            int num = i + 1;
            string state;
            if (phase is TestPhase.Failed or TestPhase.Unsafe)
            {
                state = num < activeStepIndex ? "Done" : num == activeStepIndex ? "Failed" : "Pending";
            }
            else if (phase == TestPhase.Completed || overallStatus != JudgementStatus.NotTested && activeStepIndex >= defs.Count && !IsTesting)
            {
                state = overallStatus == JudgementStatus.Ng && num == activeStepIndex ? "Failed" : "Done";
            }
            else if (IsTesting && activeStepIndex > 0)
            {
                state = num < activeStepIndex ? "Done" : num == activeStepIndex ? "Active" : "Pending";
            }
            else
            {
                state = "Pending";
            }

            next.Add(new WorkflowStepItem(num, defs[i], state));
        }

        if (WorkflowSteps.Count == next.Count)
        {
            bool identical = true;
            for (int i = 0; i < next.Count; i++)
            {
                if (WorkflowSteps[i] != next[i]) { identical = false; break; }
            }
            if (identical) return;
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
        JudgeItemKeys.Vacuum => Loc.T("LblMaxVacuum", "Max vacuum"),
        JudgeItemKeys.InletPower => Loc.T("LblInletPower", "Inlet power"),
        JudgeItemKeys.InletEfficiency => Loc.T("LblInletEfficiency", "Inlet efficiency"),
        _ => itemKey
    };
}
