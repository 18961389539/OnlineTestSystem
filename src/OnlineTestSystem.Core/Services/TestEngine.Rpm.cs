using System.Diagnostics;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 老程序转速采集口径（frmTest.bgwReadRPM_Work / GetAverageTestHandP）：
/// 启用时后台周期约 2s 读取 SDD4040 脉冲计数并换算 RPM；
/// 正式采样的每一拍抓取当前后台转速，测试记录最终保存最后一拍值（再乘标定档 KRpm）。
/// 读取失败只记日志并保留上一拍值，不中止测试。
/// </summary>
public sealed partial class TestEngine
{
    private readonly OnlineTestSystem.Core.Interfaces.IRpmMeter? _rpm;
    private int _latestRawRpm;
    private int _lastSampledRawRpm;
    private CancellationTokenSource? _rpmLoopCts;
    private Task? _rpmLoopTask;

    /// <summary>后台最近一次成功换算的原始转速（RPM，未乘 KRpm）。</summary>
    public int LatestRawRpm => Volatile.Read(ref _latestRawRpm);

    private bool RpmSamplingEnabled => _rpm != null && _settings.EnableRpmSensor;

    private void StartRpmSampling(CancellationToken testCt)
    {
        if (!RpmSamplingEnabled) return;
        Volatile.Write(ref _latestRawRpm, 0);
        Volatile.Write(ref _lastSampledRawRpm, 0);
        _rpmLoopCts = CancellationTokenSource.CreateLinkedTokenSource(testCt);
        CancellationToken token = _rpmLoopCts.Token;
        _rpmLoopTask = Task.Run(() => RpmLoopAsync(token), CancellationToken.None);
    }

    private async Task RpmLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                int? rpm = await _rpm!.ReadRpmAsync(ct).ConfigureAwait(false);
                if (rpm.HasValue)
                    Volatile.Write(ref _latestRawRpm, rpm.Value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // 老程序：读取失败 SaveFailLog 后继续下一轮，沿用上一拍值。
                LogMessage?.Invoke($"[RPM] read failed: {ex.Message}");
            }

            // 真实 SDD4040 驱动内部已含 2s 测速窗口；测试桩立即返回时补足 2s 轮询周期。
            if (sw.ElapsedMilliseconds < 500)
            {
                try { await Task.Delay(RpmCalculator.LegacySampleWindowMs, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private void CaptureRpmForSample()
    {
        if (!RpmSamplingEnabled) return;
        Volatile.Write(ref _lastSampledRawRpm, Volatile.Read(ref _latestRawRpm));
    }

    private int ResolveFinalRpm(double kRpm)
    {
        int raw = Volatile.Read(ref _lastSampledRawRpm);
        if (raw == 0) raw = Volatile.Read(ref _latestRawRpm);
        return RpmCalculator.ApplyCalibration(raw, kRpm);
    }

    private async Task StopRpmSamplingAsync()
    {
        CancellationTokenSource? cts = _rpmLoopCts;
        Task? task = _rpmLoopTask;
        _rpmLoopCts = null;
        _rpmLoopTask = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        if (task != null)
        {
            try { await task.ConfigureAwait(false); } catch { }
        }
        cts.Dispose();
    }
}
