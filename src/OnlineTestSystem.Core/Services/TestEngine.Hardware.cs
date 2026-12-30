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
            return false;
        }

        if (!ok)
            LogMessage?.Invoke($"[IO] Relay channel {channel} set {(on ? "ON" : "OFF")} failed (no response or mismatched response)");

        return ok;
    }

    /// <summary>
    /// 初始化气缸与红绿灯（对应 VB6 initCylinder，frmMain.frm:2096-2106）。
    /// 通道号按 <see cref="IoChannelMapping"/> 取（默认 Y3 全开气缸、Y4 效率气缸、Y6 绿灯、Y7 红灯）。
    /// 四路全部成功才返回 true；任一路失败说明气路状态不可信，测试不得开始。
    /// </summary>
    private async Task<bool> ResetCylindersAndLightsAsync(CancellationToken ct)
    {
        _redLightCts?.Cancel();
        bool ok = await TrySetChannelAsync(_ioMap.RedLight, false, ct);
        ok &= await TrySetChannelAsync(_ioMap.GreenLight, false, ct);
        ok &= await TrySetChannelAsync(_ioMap.OpenCylinder, true, ct);
        ok &= await TrySetChannelAsync(_ioMap.EtaCylinder, false, ct);
        return ok;
    }

    /// <summary>
    /// 开测初始化：气缸与红绿灯复位后，按配方 <see cref="VacuumModelSetting.PowerSupplyType"/>
    /// 选通供电输出（先断另一路再通目标路，回读确认互锁）。
    /// </summary>
    private async Task<bool> InitCylindersAsync(CancellationToken ct)
    {
        if (!await ResetCylindersAndLightsAsync(ct)) return false;
        if (!await SelectRecipeSupplyAsync(ct)) return false;
        return true;
    }

    /// <summary>
    /// 按当前配方选通供电：供电方式为程控时走 PA63000 / 数控直流电源（设定值 + 容差回读），
    /// 否则沿用 IO 继电器互锁（Y1 直流 / Y2 交流）。失败记日志，由调用方中止测试。
    /// </summary>
    private async Task<bool> SelectRecipeSupplyAsync(CancellationToken ct)
    {
        try
        {
            var result = await _supply.StartAsync(_model, ct);
            if (!result.Ok)
            {
                string typeLabel = _model.EffectivePowerSupplyType == PowerSupplyType.Dc ? "DC supply" : "AC supply";
                LogMessage?.Invoke($"[Supply] {typeLabel} start failed: {result.ErrorKey ?? "unknown"}");
                _lastSampleFailure = SupplyFailureMessage(result.ErrorKey);
                return false;
            }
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
        _ => L("ErrSupplySelect", "Supply select failed - Test Fail")
    };

    /// <summary>测试结束自动切断供电（程控电源输出 + 两路 IO 供电）；失败只记日志，不丢弃已完成的测量结果。</summary>
    private async Task TurnOffSupplyAsync(CancellationToken ct)
    {
        try
        {
            if (!await _supply.TurnOffAsync(ct))
                LogMessage?.Invoke("[Supply] Failed to cut power after test (output not confirmed off)");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Supply] Cutting power after test threw an exception: {ex.Message}");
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
            // 中止先切断供电（含程控电源输出），再复位气缸与灯（不能反过来重新选通配方供电）
            bool supplyOff = await _supply.TurnOffAsync(linkedCts.Token);
            outputsSafe = supplyOff && await ResetCylindersAndLightsAsync(linkedCts.Token);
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
