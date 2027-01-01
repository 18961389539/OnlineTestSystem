using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>判定项 NG 停机后，操作员在界面上的选择。</summary>
public enum NgHoldDecision
{
    /// <summary>继续执行尚未执行的剩余步骤（已测步骤不重跑）。</summary>
    ContinueRemaining,
    /// <summary>本台按 NG 结束，走正常收尾保存记录并回到待机。</summary>
    EndTestAsNg
}

/// <summary>
/// 测试引擎的 NG 停机等待部分（partial 拆分）。
/// 任一步骤产出 NG 判定后立即切断供电并停机，发布 <see cref="TestPhase.WaitingNgConfirm"/>
/// 快照，等待操作员显式确认「继续剩余步骤」或「结束判 NG」后才放行后续流程。
/// </summary>
public sealed partial class TestEngine
{
    private readonly object _ngHoldGate = new();
    private TaskCompletionSource<NgHoldDecision>? _ngHoldDecisionTcs;

    /// <summary>当前是否正在等待操作员确认 NG 停机（期间测试序列暂停，供电已切断）。</summary>
    public bool IsWaitingNgConfirm
    {
        get
        {
            lock (_ngHoldGate)
                return _ngHoldDecisionTcs != null;
        }
    }

    /// <summary>操作员确认：继续执行剩余步骤。未处于 NG 停机等待时返回 false。</summary>
    public bool ContinueAfterNgHold() => TryResolveNgHold(NgHoldDecision.ContinueRemaining);

    /// <summary>操作员确认：本台按 NG 结束并保存记录。未处于 NG 停机等待时返回 false。</summary>
    public bool EndTestAsNgAfterHold() => TryResolveNgHold(NgHoldDecision.EndTestAsNg);

    private bool TryResolveNgHold(NgHoldDecision decision)
    {
        TaskCompletionSource<NgHoldDecision>? tcs;
        lock (_ngHoldGate)
        {
            tcs = _ngHoldDecisionTcs;
            if (tcs == null) return false;
            // 先清空再落结果：重复点击/连点只接受第一次确认。
            _ngHoldDecisionTcs = null;
        }
        return tcs.TrySetResult(decision);
    }

    /// <summary>
    /// 步骤判定出 NG 后的停机与人工确认：
    /// 切断供电并复位输出（未确认安全则按中止处理）→ 放行维度收口为禁止放行并撤回绿灯/PLC 信号
    /// → 红灯常亮 → 发布等待确认快照 → 挂起直到 <see cref="ContinueAfterNgHold"/> 或
    /// <see cref="EndTestAsNgAfterHold"/> 被调用；取消令牌触发时抛 OperationCanceledException。
    /// </summary>
    private async Task<(NgHoldDecision Decision, bool Aborted)> HoldForNgConfirmationAsync(
        TestContext context,
        TestRecord record,
        CalibrationProfile calib,
        bool useBarcode,
        bool hasRemainingSteps,
        CancellationToken ct)
    {
        if (!await TryStopOutputsForNgHoldAsync(ct).ConfigureAwait(false))
        {
            _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
            await AbortTestAsync(
                L("ErrOutputsUnsafe", "Outputs could not be reset. Keep the test bench powered off and contact maintenance."),
                ct).ConfigureAwait(false);
            return (default, true);
        }

        // 放行维度同步收口：测量已判 NG，禁止放行；撤销绿灯与 PLC 放行信号（红灯由停机逻辑保持常亮）。
        bool barcodeConfirmed = !useBarcode || (IsBarcodeConfirmed?.Invoke() ?? true);
        bool isSimulation = _currentOutcome.IsSimulation;
        var holdOutcome = new TestOutcome
        {
            Measurement = JudgementStatus.Ng,
            Validity = isSimulation ? TestValidity.Invalid : TestValidity.Valid,
            SaveStatus = DataSaveStatus.Pending,
            DeviceStatus = ReleaseDeviceStatus.Normal,
            IsSimulation = isSimulation,
            BarcodeConfirmed = barcodeConfirmed,
            BarcodeCancelled = false,
            CalibrationExpired = ProductReleasePolicy.IsCalibrationExpired(calib),
            AllowExpiredCalibration = AllowExpiredCalibration
        };
        var applied = await ApplyReleaseOutcomeAsync(holdOutcome, record, applyTowerLights: true, ct)
            .ConfigureAwait(false);

        // 红灯常亮提示 NG 停机；撤销任何延时熄灭定时器，避免等待确认期间红灯自行熄灭。
        _redLightCts?.Cancel();
        _redLightCts?.Dispose();
        _redLightCts = null;
        await TrySetChannelAsync(_ioMap.RedLight, true, ct).ConfigureAwait(false);

        var decisionTcs = new TaskCompletionSource<NgHoldDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_ngHoldGate)
        {
            _ngHoldDecisionTcs = decisionTcs;
        }
        try
        {
            Publish(WithRelease(CurrentSnapshot with
            {
                Phase = TestPhase.WaitingNgConfirm,
                OverallStatus = JudgementStatus.Ng,
                OutputsSafe = true,
                StepJudgements = context.Judgements.ToArray(),
                StepProgress = 1,
                StepRemainingSeconds = 0,
                StepMessage = L("StepNgHold", "NG detected - test stopped, waiting for manual confirmation"),
                CanContinueAfterNgHold = hasRemainingSteps
            }, applied.Outcome, applied.Decision, applied.ReasonCode));

            NgHoldDecision decision = await decisionTcs.Task.WaitAsync(ct).ConfigureAwait(false);
            return (decision, false);
        }
        finally
        {
            lock (_ngHoldGate)
            {
                if (ReferenceEquals(_ngHoldDecisionTcs, decisionTcs))
                    _ngHoldDecisionTcs = null;
            }
        }
    }

    /// <summary>
    /// NG 停机：切断供电（含程控电源）并将气缸与灯复位到安全姿态（四缸全缩回通大气，不套用任何步骤气路）。
    /// 与 <see cref="AbortTestAsync"/> 同一套安全语义（超时上限、取消传播），但保留测试上下文供人工确认后继续；
    /// 返回 false 表示未能确认输出安全。
    /// </summary>
    private async Task<bool> TryStopOutputsForNgHoldAsync(CancellationToken ct)
    {
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linkedCts.CancelAfter(OutputShutdownTimeout);
            bool supplyOff = await _supply.TurnOffAsync(linkedCts.Token).ConfigureAwait(false);
            bool cylindersOk = await ResetCylindersAndLightsAsync(linkedCts.Token).ConfigureAwait(false);
            if (!supplyOff || !cylindersOk)
                LogMessage?.Invoke("[NGHold] Failed to confirm outputs are safe after NG; test aborted.");
            return supplyOff && cylindersOk;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke("[NGHold] Stopping outputs timed out; hardware state is unknown.");
            return false;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[NGHold] Stopping outputs threw an exception: {ex.Message}");
            return false;
        }
    }
}
