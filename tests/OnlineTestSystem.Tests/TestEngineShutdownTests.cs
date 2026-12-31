using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 停机路径：关闭全部输出的等待必须有上限。
/// 暂停监控、切换页面、退出程序都要等这一步；驱动死等串口应答时若没有超时，
/// 整个停机流程会一起挂住，操作员只能断电或强杀进程。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class TestEngineShutdownTests
{
    [Fact]
    public async Task StopOutputsAsync_TimesOutAndReportsUnsafeInsteadOfHanging()
    {
        await using var hw = new HardwareManager();
        await using var io = new HangingIoController();
        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            OutputShutdownTimeout = TimeSpan.FromMilliseconds(200)
        };

        var logs = new List<string>();
        engine.LogMessage += msg => { lock (logs) logs.Add(msg); };

        var started = DateTime.UtcNow;
        bool safe = await engine.StopOutputsAsync();
        var elapsed = DateTime.UtcNow - started;

        Assert.False(safe);
        Assert.True(elapsed < TimeSpan.FromSeconds(5),
            $"StopOutputsAsync should be bounded by OutputShutdownTimeout, took {elapsed.TotalSeconds:0.0}s");
        Assert.False(engine.CurrentSnapshot.OutputsSafe);
        lock (logs)
            Assert.Contains(logs, x => x.Contains("timed out", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task StopOutputsAsync_CallerCancellationStillPropagates()
    {
        await using var hw = new HardwareManager();
        await using var io = new HangingIoController();
        var engine = new TestEngine(io, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
        {
            OutputShutdownTimeout = TimeSpan.FromSeconds(30)
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        // 调用方主动取消（关窗/退出）不能被当成「超时」吞掉，必须原样抛出，
        // 否则上层会以为已经做过一次完整的停机尝试。
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.StopOutputsAsync(cts.Token));
    }

    /// <summary>永不返回、只服从取消令牌的 IO 控制器：模拟驱动内部死等串口应答。</summary>
    private sealed class HangingIoController : IIOController
    {
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
            => Task.FromResult(false);

        public async Task<bool> SetAllOffAsync(CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return true; // 不可达，仅满足返回类型
        }

        public Task<bool> SetAllAsync(bool on, CancellationToken ct = default) => SetAllOffAsync(ct);
        public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default) => Task.FromResult<bool[]?>(null);
        public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default) => Task.FromResult<bool[]?>(null);
        public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default) => Task.FromResult<IoChannelMode?>(null);
        public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default) => Task.FromResult(false);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
