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
            LogMessage?.Invoke($"[IO] 继电器通道 {channel} 置 {(on ? "ON" : "OFF")} 异常：{ex.Message}");
            return false;
        }

        if (!ok)
            LogMessage?.Invoke($"[IO] 继电器通道 {channel} 置 {(on ? "ON" : "OFF")} 失败（无应答或应答不符）");

        return ok;
    }

    /// <summary>
    /// 初始化气缸与红绿灯（对应 VB6 initCylinder，frmMain.frm:2096-2106）。
    /// 四路全部成功才返回 true；任一路失败说明气路状态不可信，测试不得开始。
    /// </summary>
    private async Task<bool> InitCylindersAsync(CancellationToken ct)
    {
        _redLightCts?.Cancel();
        bool ok = await TrySetChannelAsync(3, false, ct);
        ok &= await TrySetChannelAsync(4, false, ct);
        ok &= await TrySetChannelAsync(1, true, ct);
        ok &= await TrySetChannelAsync(2, false, ct);
        return ok;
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
            outputsSafe = await InitCylindersAsync(linkedCts.Token);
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
