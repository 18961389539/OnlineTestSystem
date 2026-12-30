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
    private void OnSnapshotUpdated(TestSnapshot snap)
    {
        bool justStarted = snap.Phase == TestPhase.StartingStep && _lastSnapshotPhase != TestPhase.StartingStep;
        if (justStarted)
            _activeShiftSerialNumber = SerialNumber;
        bool justCompleted = snap.Phase == TestPhase.Completed && _lastSnapshotPhase != TestPhase.Completed;
        _lastSnapshotPhase = snap.Phase;
        if (justCompleted)
            // 只有真正允许放行才播「合格提示音」；测量 OK 但未保存/模拟/禁止放行不播合格音，避免误导操作工。
            App.PlayResultSound(snap.ReleaseDecision == ReleaseDecision.Allowed);

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            CurrentPhase = snap.Phase;
            if (justStarted)
                ResultPersistenceStatus = ResultSaveState.None;
            TemperatureText = snap.Environment.Temperature.ToString("0.0");
            HumidityText = snap.Environment.Humidity.ToString("0.0");
            PressureText = snap.Environment.AtmosphericPressure.ToString("0.0");
            // 默认值/混合值参与计算时在环境条直接警示，避免操作员把默认环境当成实测。
            bool envFallback = snap.Environment.Quality is EnvironmentDataQuality.Default
                    or EnvironmentDataQuality.Mixed or EnvironmentDataQuality.Invalid
                || !string.IsNullOrWhiteSpace(snap.Environment.FallbackFields);
            IsEnvironmentFallback = envFallback;
            EnvironmentQualityHint = envFallback
                ? Loc.F("TxtEnvFallbackActive", "默认环境值参与计算（{0}）",
                    string.IsNullOrWhiteSpace(snap.Environment.FallbackReason)
                        ? snap.Environment.Quality.ToString()
                        : snap.Environment.FallbackReason)
                : string.Empty;
            TestTimeText = snap.ElapsedSeconds.ToString();

            RtVoltage = snap.LiveElectric.Voltage.ToString("0.00");
            RtCurrent = snap.LiveElectric.Current.ToString("0.00");
            RtPower = snap.LiveElectric.Power.ToString("0.00");
            RtFrequency = snap.LiveElectric.Frequency.ToString("0");
            IsLiveElectricAvailable = snap.IsLiveElectricAvailable;
            if (snap.LiveElectricUpdatedAt is DateTimeOffset updatedAt)
            {
                _lastMeterUpdatedAt = updatedAt;
                LastMeterUpdateText = Loc.F(
                    "TxtLastMeterUpdate",
                    "Meter updated {0}",
                    updatedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            }
            UpdateHardwareConnectionStatus();

            OpenFlow = snap.OpenFlow;
            OpenPower = snap.OpenPower;
            OpenCurrent = snap.OpenCurrent;
            InletPower = snap.InletPower;
            InletEfficiency = snap.InletEfficiency;
            MaxVacuum = snap.MaxVacuum;
            if (!string.IsNullOrEmpty(snap.InletLimitStep))
                ApplyInletLimits(ActiveModel.GetStepLimit(snap.InletLimitStep));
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
                HardwareWarning = snap.StepMessage;
                HardwareWarningDetail = snap.StepMessage;
            }
            else if (wasUnsafe)
            {
                UpdateHardwareWarning(_lastHardwareErrors);
            }
            StepMessage = snap.Phase == TestPhase.Completed && !string.IsNullOrEmpty(_completionStepMessage)
                ? _completionStepMessage
                : snap.StepMessage;
            StartBlockReason = snap.StartBlockReason;
            StartBlockReasonCode = snap.StartBlockReasonCode;
            if (snap.Phase == TestPhase.Completed)
                _completionStepMessage = string.Empty;
            NgReasonText = BuildNgReasonText(snap);
            IsTesting = snap.Phase is TestPhase.StartingStep
                or TestPhase.WaitingStabilize
                or TestPhase.Sampling
                or TestPhase.SwitchingStep
                or TestPhase.Finalizing;
            IsWaitingPowerOff = snap.IsWaitingPowerOff;

            StepIndex = snap.StepIndex;
            TotalSteps = snap.TotalSteps;
            StepRemainingSeconds = snap.StepRemainingSeconds;
            HasProgress = IsTesting && snap.TotalSteps > 0;
            OverallProgress = HasProgress
                ? ((snap.StepIndex - 1) + snap.StepProgress) / snap.TotalSteps
                // 流程已结束：合并后的进度条常驻显示，完成态应显示 100% 而不是回到 0%
                : snap.OverallStatus is JudgementStatus.Ok or JudgementStatus.Ng ? 1 : 0;
            ProgressText = BuildProgressText(snap);

            RefreshWorkflowSteps(snap.StepIndex, snap.Phase, snap.OverallStatus);
            AppendWaveformSample(snap.LiveElectric);
        });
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
        LastMeterUpdateText = _lastMeterUpdatedAt is DateTimeOffset t
            ? Loc.F("TxtLastMeterUpdate", "Meter updated {0}", t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))
            : Loc.T("TxtMeterWaiting", "Waiting for meter data");
        UpdateLastTestFromRecord(_lastTestRecord);
        _engine.RefreshLocalizedWaitingMessage();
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
