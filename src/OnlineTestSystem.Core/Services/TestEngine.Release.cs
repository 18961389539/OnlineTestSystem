using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Product Release 部分（partial 拆分）。
/// 绿灯、PLC 放行信号、MES 合格上传全部在这里消费 <see cref="IProductReleasePolicy"/> 的同一结论，
/// 测试序列任何阶段都不得绕开该服务自行点亮绿灯或发出放行。
/// </summary>
public sealed partial class TestEngine
{
    private IProductReleasePolicy _releasePolicy = new ProductReleasePolicy();
    private readonly SemaphoreSlim _releaseOutputGate = new(1, 1);
    private readonly object _mesUploadGate = new();
    private readonly HashSet<string> _mesUploadedOrInFlight = new(StringComparer.Ordinal);

    private TestOutcome _currentOutcome = new();
    private TestRecord? _currentOutcomeRecord;
    private ReleaseDecision _currentReleaseDecision = ReleaseDecision.Forbidden;
    private string _currentReleaseReasonCode = ReleaseReasonCodes.MeasurementNotJudged;

    /// <summary>统一放行策略；替换为 null 时自动回退默认 fail-closed 策略。</summary>
    public IProductReleasePolicy ReleasePolicy
    {
        get => _releasePolicy;
        set => _releasePolicy = value ?? new ProductReleasePolicy();
    }

    /// <summary>可选 PLC 放行信号端口；注入后仅允许在策略判 Allowed 时置 true。</summary>
    public IPlcReleaseSignal? PlcReleaseSignal { get; set; }

    /// <summary>可选 MES 合格上传端口；注入后仅在策略判 Allowed 且记录已保存时调用。</summary>
    public IMesQualifiedUpload? MesQualifiedUpload { get; set; }

    /// <summary>MES 合格上传超时上限，避免 MES 网络异常拖死测试收尾。</summary>
    public TimeSpan MesUploadTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>宿主注入的模拟判定（仅测试替身使用）；为空时按引擎配置与环参来源判定。产品运行时不会出现模拟结果。</summary>
    public Func<bool>? IsSimulationMode { get; set; }

    /// <summary>宿主注入的条码确认状态；为空时非空条码视为已确认（兼容无独立确认标志的宿主）。</summary>
    public Func<bool>? IsBarcodeConfirmed { get; set; }

    /// <summary>宿主查询指定记录的实际落库结果；返回 null 表示宿主未跟踪该记录。</summary>
    public Func<TestRecord, DataSaveStatus?>? GetRecordSaveStatus { get; set; }

    /// <summary>是否允许使用过期标定（默认 false：标定过期禁止放行）。</summary>
    public bool AllowExpiredCalibration { get; set; }

    public TestOutcome CurrentOutcome => _currentOutcome;
    public TestRecord? CurrentOutcomeRecord => _currentOutcomeRecord;
    public ReleaseDecision CurrentReleaseDecision => _currentReleaseDecision;
    public string CurrentReleaseReasonCode => _currentReleaseReasonCode;

    /// <summary>放行决策变化通知（在硬件输出应用完成后触发；订阅方只读，不得重入硬件写）。</summary>
    public event Action<ReleaseDecision, TestOutcome>? ReleaseDecisionChanged;

    private bool ResolveIsSimulation(EnvironmentReading env)
        => IsSimulationMode?.Invoke()
           ?? (_settings.UseMockHardware || env.Quality == EnvironmentDataQuality.Mock);

    internal static TestSnapshot WithRelease(
        TestSnapshot snapshot,
        TestOutcome outcome,
        ReleaseDecision decision,
        string reasonCode)
        => snapshot with
        {
            TestValidity = outcome.Validity,
            SaveStatus = outcome.SaveStatus,
            DeviceStatus = outcome.DeviceStatus,
            ReleaseDecision = decision,
            ReleaseReasonCode = reasonCode
        };

    /// <summary>
    /// 评估并应用放行结果：
    /// · Allowed：先确认 PLC 放行信号（若有）与绿灯写入成功，再触发一次 MES 合格上传；
    ///   任一放行输出写入失败立即回退为 Forbidden，撤回绿灯与 PLC 信号。
    /// · ManualReview / Forbidden：强制熄灭绿灯、撤销 PLC 放行信号，绝不触发 MES 合格上传。
    /// </summary>
    private async Task<(ReleaseDecision Decision, TestOutcome Outcome, string ReasonCode)> ApplyReleaseOutcomeAsync(
        TestOutcome outcome,
        TestRecord? record,
        bool applyTowerLights,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        await _releaseOutputGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        TestOutcome effectiveOutcome;
        ReleaseDecision decision;
        string reasonCode;
        try
        {
            if (_releasePolicy is ProductReleasePolicy standardPolicy)
            {
                var evaluation = standardPolicy.EvaluateDetailed(outcome);
                decision = evaluation.Decision;
                reasonCode = evaluation.ReasonCode;
            }
            else
            {
                decision = _releasePolicy.Evaluate(outcome);
                reasonCode = ProductReleasePolicy.ReasonCodeFor(outcome, decision);
            }

            // 授权多点校验之一：产品放行前再次校验授权；无效则强制禁止放行（不点绿灯/不写 PLC/MES）。
            if (!LicenseGuard.Check(out MachineLicenseValidationResult licenseResult))
            {
                decision = ReleaseDecision.Forbidden;
                reasonCode = ReleaseReasonCodes.LicenseInvalid;
                LogMessage?.Invoke($"[Release] License invalid [{licenseResult.ReasonCode}]: {licenseResult.Message}; release forbidden.");
            }

            effectiveOutcome = outcome;
            bool allow = decision == ReleaseDecision.Allowed;

            if (allow)
            {
                // PLC 放行信号先确认写入成功，再点绿灯；任何一步失败都按「输出状态未知」撤回放行。
                bool plcOk = await WritePlcReleaseAsync(true, ct).ConfigureAwait(false);
                bool greenOk = plcOk && await TrySetChannelAsync(_ioMap.GreenLight, true, ct).ConfigureAwait(false);
                if (!greenOk)
                {
                    LogMessage?.Invoke("[Release] Release output write failed; revoking release (green OFF / PLC release OFF).");
                    allow = false;
                    decision = ReleaseDecision.Forbidden;
                    reasonCode = ReleaseReasonCodes.ReleaseOutputFailed;
                    effectiveOutcome = outcome with { DeviceStatus = ReleaseDeviceStatus.OutputUnknown };
                    await RevokeReleaseOutputsUnsafeAsync().ConfigureAwait(false);
                }
                else
                {
                    if (applyTowerLights)
                    {
                        await SafeTowerChannelAsync(_ioMap.YellowLight, false).ConfigureAwait(false);
                        await SafeTowerChannelAsync(_ioMap.RedLight, false).ConfigureAwait(false);
                    }

                    // MES 合格上传只认同一个 Allowed 决策，且按 RecId 去重，绝不因状态刷新重复上传。
                    if (effectiveOutcome.SaveStatus == DataSaveStatus.Saved
                        && !effectiveOutcome.IsSimulation
                        && MesQualifiedUpload != null
                        && record != null)
                    {
                        await TryUploadMesQualifiedAsync(record).ConfigureAwait(false);
                    }
                }
            }

            if (!allow)
            {
                // 非放行状态：绿灯与 PLC 放行信号必须熄灭/撤销（即使取消令牌已触发也要执行关断）。
                await RevokeReleaseOutputsUnsafeAsync().ConfigureAwait(false);

                if (applyTowerLights)
                {
                    if (decision == ReleaseDecision.ManualReview)
                    {
                        await SafeTowerChannelAsync(_ioMap.YellowLight, true).ConfigureAwait(false);
                        await SafeTowerChannelAsync(_ioMap.RedLight, false).ConfigureAwait(false);
                    }
                    else if (effectiveOutcome.Measurement == JudgementStatus.Ng)
                    {
                        // NG 红灯由测量 NG 提示逻辑维护，这里只保证绿灯灭、黄灯灭。
                        await SafeTowerChannelAsync(_ioMap.YellowLight, false).ConfigureAwait(false);
                    }
                    else if (effectiveOutcome.DeviceStatus != ReleaseDeviceStatus.Normal)
                    {
                        await SafeTowerChannelAsync(_ioMap.YellowLight, false).ConfigureAwait(false);
                        await SafeTowerChannelAsync(_ioMap.RedLight, true).ConfigureAwait(false);
                    }
                    else if (effectiveOutcome.Measurement == JudgementStatus.Ok)
                    {
                        // 测量 OK 但未满足放行（保存失败/待保存/模拟/标定过期等）：黄灯保持，红灯灭，绿灯灭。
                        await SafeTowerChannelAsync(_ioMap.YellowLight, true).ConfigureAwait(false);
                        await SafeTowerChannelAsync(_ioMap.RedLight, false).ConfigureAwait(false);
                    }
                    else
                    {
                        await SafeTowerChannelAsync(_ioMap.YellowLight, false).ConfigureAwait(false);
                    }
                }
            }

            _currentOutcome = effectiveOutcome;
            if (record != null) _currentOutcomeRecord = record;
            _currentReleaseDecision = decision;
            _currentReleaseReasonCode = reasonCode;
        }
        finally
        {
            _releaseOutputGate.Release();
        }

        try
        {
            ReleaseDecisionChanged?.Invoke(decision, effectiveOutcome);
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Release] ReleaseDecisionChanged subscriber failed: {ex.Message}");
        }

        return (decision, effectiveOutcome, reasonCode);
    }

    private async Task RevokeReleaseOutputsUnsafeAsync()
    {
        // 使用 CancellationToken.None：即使上层取消测试/停机，也绝不能因为取消而漏关绿灯或 PLC 放行信号。
        try { await _io.SetChannelAsync(_ioMap.GreenLight, false, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { LogMessage?.Invoke($"[Release] Failed to force green light OFF: {ex.Message}"); }
        await WritePlcReleaseAsync(false, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task SafeTowerChannelAsync(int channel, bool on)
    {
        try { await _io.SetChannelAsync(channel, on, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { LogMessage?.Invoke($"[Tower] Channel {channel} lamp write failed: {ex.Message}"); }
    }

    private async Task<bool> WritePlcReleaseAsync(bool releaseAllowed, CancellationToken ct)
    {
        var port = PlcReleaseSignal;
        if (port == null) return true;

        try
        {
            bool ok = await port.SetReleaseAsync(releaseAllowed, ct).ConfigureAwait(false);
            if (!ok)
                LogMessage?.Invoke($"[Release] PLC release signal set {(releaseAllowed ? "ON" : "OFF")} failed (no confirmation).");
            return ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Release] PLC release signal write threw an exception: {ex.Message}");
            return false;
        }
    }

    private async Task TryUploadMesQualifiedAsync(TestRecord record)
    {
        var uploader = MesQualifiedUpload;
        if (uploader == null) return;

        lock (_mesUploadGate)
        {
            if (!_mesUploadedOrInFlight.Add(record.RecId))
                return; // 已上传或正在上传，同一 RecId 不重复发合格上传
        }

        try
        {
            using var timeoutCts = new CancellationTokenSource(MesUploadTimeout);
            await uploader.UploadQualifiedAsync(record, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_mesUploadGate) _mesUploadedOrInFlight.Remove(record.RecId);
            LogMessage?.Invoke($"[MES] Qualified upload failed for {record.RecId}: {ex.Message}");
        }
    }

    /// <summary>开测复位/中止/停机时撤销 PLC 放行信号并置为禁止放行（幂等，可重复调用）。</summary>
    public async Task DeassertReleaseAsync(CancellationToken ct = default)
    {
        await _releaseOutputGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await WritePlcReleaseAsync(false, CancellationToken.None).ConfigureAwait(false);
            _currentReleaseDecision = ReleaseDecision.Forbidden;
        }
        finally
        {
            _releaseOutputGate.Release();
        }
    }

    /// <summary>条码取消/未确认导致流程不能进入正式保存时的收口：测量判定保留展示，但绝不放行。</summary>
    private async Task<TestRecord?> AbortBeforeReleaseAsync(
        TestRecord record,
        JudgementStatus measurement,
        ReleaseDeviceStatus deviceStatus,
        bool isSimulation,
        CalibrationProfile calib,
        string stepMessage,
        CancellationToken ct)
    {
        _currentOutcomeRecord = null;
        var outcome = new TestOutcome
        {
            Measurement = measurement,
            Validity = TestValidity.Invalid,
            SaveStatus = DataSaveStatus.Pending,
            DeviceStatus = deviceStatus,
            IsSimulation = isSimulation,
            BarcodeConfirmed = false,
            BarcodeCancelled = true,
            CalibrationExpired = ProductReleasePolicy.IsCalibrationExpired(calib),
            AllowExpiredCalibration = AllowExpiredCalibration
        };

        await ApplyReleaseOutcomeAsync(outcome, record: null, applyTowerLights: false, CancellationToken.None)
            .ConfigureAwait(false);
        _currentOutcomeRecord = null;

        await AbortTestAsync(stepMessage, CancellationToken.None).ConfigureAwait(false);

        var finalOutcome = outcome with
        {
            DeviceStatus = CurrentSnapshot.OutputsSafe == false
                ? ReleaseDeviceStatus.OutputUnknown
                : outcome.DeviceStatus
        };
        string reasonCode = finalOutcome.DeviceStatus != ReleaseDeviceStatus.Normal
            ? ReleaseReasonCodes.DeviceNotNormal
            : ReleaseReasonCodes.BarcodeCancelled;
        _currentOutcome = finalOutcome;
        _currentReleaseReasonCode = reasonCode;
        _currentReleaseDecision = ReleaseDecision.Forbidden;

        Publish(WithRelease(CurrentSnapshot with
        {
            OverallStatus = measurement
        }, finalOutcome, ReleaseDecision.Forbidden, reasonCode));
        return null;
    }

    /// <summary>
    /// 外部事实变化后（如手动重试保存成功、标定配置更新）对当前这台产品重新评估放行。
    /// 仍然走同一个 <see cref="ReleasePolicy"/>：重试保存成功不会自动豁免模拟/输出未知/标定过期等红线。
    /// </summary>
    public async Task<ReleaseDecision> ReevaluateCurrentReleaseAsync(CancellationToken ct = default)
    {
        var record = _currentOutcomeRecord;
        var outcome = _currentOutcome;
        if (record == null)
            return _currentReleaseDecision;

        var reportedSave = GetRecordSaveStatus?.Invoke(record);
        bool isSimulation = IsSimulationMode?.Invoke() ?? outcome.IsSimulation;
        outcome = outcome with
        {
            SaveStatus = reportedSave ?? outcome.SaveStatus,
            IsSimulation = isSimulation,
            Validity = isSimulation ? TestValidity.Invalid : outcome.Validity,
            AllowExpiredCalibration = AllowExpiredCalibration
        };

        var applied = await ApplyReleaseOutcomeAsync(outcome, record, applyTowerLights: true, ct).ConfigureAwait(false);

        string stepMessage = applied.Outcome.DeviceStatus != ReleaseDeviceStatus.Normal
            ? L("ErrOutputsUnsafe", "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
            : applied.Outcome.SaveStatus == DataSaveStatus.Failed
                ? L("ErrResultNotSaved", "Test finished but the record was NOT saved - notify maintenance")
                : applied.Outcome.Measurement == JudgementStatus.Ng
                    ? L("StepTestNg", "Test NG,Please Retest")
                    : L("StepTestFinish", "Test Finish");

        Publish(WithRelease(CurrentSnapshot with
        {
            OverallStatus = applied.Outcome.Measurement,
            StepMessage = stepMessage
        }, applied.Outcome, applied.Decision, applied.ReasonCode));

        return applied.Decision;
    }
}
