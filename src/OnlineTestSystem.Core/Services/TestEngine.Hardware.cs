using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试引擎的 Hardware 部分（partial 拆分，主文件为 TestEngine.cs）。
/// </summary>
public sealed partial class TestEngine
{
    private async Task<bool> TrySetChannelAsync(int channel, bool on, CancellationToken ct)
    {
        bool ok;
        try
        {
            ok = await _io.SetChannelAsync(channel, on, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} threw an exception: {ex.Message}");
            RecordTestEvent("DeviceAction", "IOChannel", $"Y{channel}={(on ? "ON" : "OFF")}: {ex.Message}", success: false);
            return false;
        }

        if (!ok)
            LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} failed (no response or mismatched response)");

        RecordTestEvent("DeviceAction", "IOChannel", $"Y{channel}={(on ? "ON" : "OFF")}", success: ok);
        return ok;
    }

    /// <summary>
    /// 初始化气缸与红绿灯（对应 VB6 initCylinder，frmMain.frm:2096-2106）。
    /// 通道号按 <see cref="IoChannelMapping"/> 取（默认 Y3 全开、Y4 效率1、Y9 效率2、Y10 效率3、Y6 绿灯、Y7 红灯）。
    /// 四路气缸全部成功才返回 true；任一路失败说明气路状态不可信，测试不得开始。
    /// 复位姿态 = Eta1（留效率1孔，其余三孔堵住），与旧版 initCylinder 的 (全开=伸, 效率=缩) 等价。
    /// </summary>
    private async Task<bool> ResetCylindersAndLightsAsync(CancellationToken ct)
    {
        _redLightCts?.Cancel();
        await DeassertReleaseAsync(CancellationToken.None);
        bool ok = await TrySetChannelAsync(_ioMap.RedLight, false, ct);
        ok &= await TrySetChannelAsync(_ioMap.GreenLight, false, ct);
        ok &= await TrySetChannelAsync(_ioMap.OpenCylinder, true, ct);
        ok &= await TrySetChannelAsync(_ioMap.EtaCylinder, false, ct);
        ok &= await TrySetChannelAsync(_ioMap.EtaCylinder2, true, ct);
        ok &= await TrySetChannelAsync(_ioMap.EtaCylinder3, true, ct);
        return ok;
    }

    /// <summary>
    /// 开测初始化：气缸与红绿灯复位后，按配方供电类型启动对应程控电源。
    /// </summary>
    private async Task<bool> InitCylindersAsync(CancellationToken ct)
    {
        if (!await ResetCylindersAndLightsAsync(ct)) return false;
        if (!await SelectRecipeSupplyAsync(ct)) return false;
        return true;
    }

    /// <summary>
    /// 按当前配方启动供电：交流走 PA63000、直流走数控直流电源（设定值 + 容差回读）。
    /// 失败记日志，由调用方中止测试。
    /// </summary>
    private async Task<bool> SelectRecipeSupplyAsync(CancellationToken ct)
    {
        try
        {
            // 上电前再解析一次方案：串口状态可能已变化，引擎必须按当下的方案上电。
            _supplyPlan = _supply.ResolvePlan(_model);
            var result = await _supply.StartAsync(_model, _supplyPlan, ct);
            if (!result.Ok)
            {
                string typeLabel = _supplyPlan.SupplyType == PowerSupplyType.Dc ? "DC supply" : "AC supply";
                LogMessage?.Invoke($"[Supply] {typeLabel} start failed: {result.ErrorKey ?? "unknown"}");
                RecordTestEvent("Supply", "Start", $"{typeLabel} start failed: {result.ErrorKey ?? "unknown"}", success: false);
                _lastSampleFailure = SupplyFailureMessage(result.ErrorKey);
                return false;
            }
            RecordTestEvent("Supply", "Start",
                $"{_supply.DeviceName} {_supply.SetVoltage:0.##}V {_supply.SetFrequencyHz:0.##}Hz", success: true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Supply] Supply switch threw an exception: {ex.Message}");
            return false;
        }
    }

    private string SupplyFailureMessage(string? errorKey) => errorKey switch
    {
        "ErrSupplyNotReady" => L("ErrSupplyNotReady", "Programmable power supply not ready - Test Fail"),
        "ErrSupplySetpoint" => L("ErrSupplySetpoint", "Power supply setpoint rejected - Test Fail"),
        "ErrSupplyOutputOn" => L("ErrSupplyOutputOn", "Power supply output on failed - Test Fail"),
        "ErrSupplyRead" => L("ErrSupplyRead", "Power supply read failed - Test Fail"),
        "ErrSupplyDropped" => L("ErrSupplyDropped", "Power supply output dropped - Test Fail"),
        "ErrSupplyFault" => L("ErrSupplyFault", "Power supply fault - Test Fail"),
        "ErrSupplyVoltageTolerance" => L("ErrSupplyVoltageTolerance", "Supply voltage out of tolerance - Test Fail"),
        "ErrSupplyFrequencyTolerance" => L("ErrSupplyFrequencyTolerance", "Supply frequency out of tolerance - Test Fail"),
        SupplyPlanReasonCodes.AcSourceDisabled => L("ErrSupplyAcSourceDisabled", "AC power source is disabled - Test Fail"),
        SupplyPlanReasonCodes.AcSourceOffline => L("ErrSupplyAcSourceOffline", "AC power source is not connected - Test Fail"),
        SupplyPlanReasonCodes.DcSupplyDisabled => L("ErrSupplyDcSupplyDisabled", "DC power supply is disabled - Test Fail"),
        SupplyPlanReasonCodes.DcSupplyOffline => L("ErrSupplyDcSupplyOffline", "DC power supply is not connected - Test Fail"),
        SupplyPlanReasonCodes.InvalidConfiguration => L("ErrSupplyInvalidConfiguration", "Supply settings are invalid - Test Fail"),
        _ => L("ErrSupplySelect", "Supply select failed - Test Fail")
    };

    /// <summary>
    /// 测试结束自动切断供电（程控电源输出）并回读确认。
    /// 返回 false 表示至少一路未确认断开（输出状态未知）：调用方保留测量记录但禁止产品放行。
    /// </summary>
    private async Task<bool> TurnOffSupplyAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(OutputShutdownTimeout);
            bool off = await _supply.TurnOffAsync(timeout.Token).ConfigureAwait(false);
            if (!off)
                LogMessage?.Invoke("[Supply] Failed to cut power after test (output not confirmed off)");
            RecordTestEvent("Supply", "Stop", off ? "Output confirmed off" : "Output not confirmed off", success: off);
            return off;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke(
                $"[Supply] Cutting power after test timed out after {OutputShutdownTimeout.TotalMilliseconds:0} ms (output state unknown).");
            return false;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Supply] Cutting power after test threw an exception: {ex.Message}");
            return false;
        }
    }

    private async Task AbortTestAsync(string stepMessage, CancellationToken ct)
    {
        _holdMessageUntilUtc = DateTime.UtcNow.AddSeconds(3);
        bool outputsSafe = false;
        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // 复用可配置的超时，而不是写死 2 秒：现场把 OutputShutdownTimeout 调大过，
            // 中止流程却仍然 2 秒就放弃，气路可能停在激励状态且无人知道。
            linkedCts.CancelAfter(OutputShutdownTimeout);
            // 中止先切断供电（含程控电源输出），再复位气缸与灯（不能反过来重新选通配方供电）。
            // 注意不能用 && 短路：即使供电未确认断开，也必须尽力熄灭绿灯/复位气缸并撤销 PLC 放行。
            bool supplyOff = await _supply.TurnOffAsync(linkedCts.Token);
            bool lampsAndCylindersOk = await ResetCylindersAndLightsAsync(linkedCts.Token);
            outputsSafe = supplyOff && lampsAndCylindersOk;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogMessage?.Invoke($"[IO] Safety reset threw an exception: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            LogMessage?.Invoke("[IO] Safety reset timed out; hardware state is unknown.");
        }

        Publish(CurrentSnapshot with
        {
            Phase = outputsSafe ? TestPhase.Failed : TestPhase.Unsafe,
            OverallStatus = JudgementStatus.NotTested,
            OutputsSafe = outputsSafe,
            StepMessage = outputsSafe
                ? stepMessage
                : L("ErrOutputsUnsafe", "Outputs could not be reset. Keep the test bench powered off and contact maintenance.")
        });
    }
}
