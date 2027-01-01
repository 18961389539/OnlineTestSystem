using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 程控电源关断：两台电源各走独立串口，暂停监控/切页/退出时应并行关断并回读，
/// 把停机等待从「两轮串口往返」压到「一轮」；任一台失败也不能跳过另一台关断。
/// </summary>
public class SupplyControllerTurnOffTests
{
    [Fact]
    public async Task EnsureAllOff_TurnsOffAcAndPsuConcurrently()
    {
        var gate = new ConcurrentTurnOffGate();
        var ac = new FakeAcPowerSource(gate);
        var psu = new FakePsu(gate);
        var controller = new SupplyController(
            psu,
            ac,
            new AppRuntimeSettings { EnablePowerSupply = true, EnableAcPowerSource = true });

        bool ok = await controller.EnsureAllOffAsync();

        Assert.True(ok);
        Assert.True(ac.TurnedOff);
        Assert.True(psu.TurnedOff);
    }

    [Fact]
    public async Task EnsureAllOff_StillTurnsOffOtherSupply_WhenOneFails()
    {
        var psu = new FakePsu(null) { FailTurnOff = true };
        var ac = new FakeAcPowerSource(null);
        var controller = new SupplyController(
            psu,
            ac,
            new AppRuntimeSettings { EnablePowerSupply = true, EnableAcPowerSource = true });

        bool ok = await controller.EnsureAllOffAsync();

        Assert.False(ok);
        Assert.True(ac.TurnedOff); // 一台失败不能跳过另一台的关断
        Assert.False(psu.TurnedOff);
    }

    /// <summary>两台电源的关断调用必须互相到达后才返回；若被串行执行，先进入的一方会等待超时。</summary>
    private sealed class ConcurrentTurnOffGate
    {
        private readonly TaskCompletionSource _acArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _psuArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task AcTurnOffAsync()
        {
            _acArrived.TrySetResult();
            await WaitPeerAsync(_psuArrived, "PSU");
        }

        public async Task PsuTurnOffAsync()
        {
            _psuArrived.TrySetResult();
            await WaitPeerAsync(_acArrived, "AC");
        }

        private static async Task WaitPeerAsync(TaskCompletionSource peer, string peerName)
        {
            var finished = await Task.WhenAny(peer.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            if (finished != peer.Task)
                throw new TimeoutException($"{peerName} turn-off was not started concurrently.");
        }
    }

    private sealed class FakeAcPowerSource(ConcurrentTurnOffGate? gate) : IAcPowerSource
    {
        public bool IsConnected => true;
        public bool TurnedOff { get; private set; }

        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<AcPowerReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<AcPowerReading?>(new AcPowerReading(
                0, 0, 0, 0, 0, 0, 0, 0, IsOutputOn: false, IsCurrentOverload: false, IsPowerFault: false, IsHighRange: false));

        public async Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
        {
            if (on) return true;
            if (gate != null) await gate.AcTurnOffAsync();
            TurnedOff = true;
            return true;
        }

        public Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> ClearFaultAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default) => Task.FromResult<uint?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakePsu(ConcurrentTurnOffGate? gate) : IPowerSupply
    {
        public bool IsConnected => true;
        public bool TurnedOff { get; private set; }
        public bool FailTurnOff { get; init; }

        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<PowerSupplyReading?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult<PowerSupplyReading?>(new PowerSupplyReading(
                0, 0, IsOutputOn: false, IsConstantCurrent: false, IsConstantVoltage: false,
                IsOverTemperature: false, IsOverCurrent: false, IsOverVoltage: false, IsFault: false));

        public async Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
        {
            if (on) return true;
            if (FailTurnOff) return false;
            if (gate != null) await gate.PsuTurnOffAsync();
            TurnedOff = true;
            return true;
        }

        public Task<bool> SetVoltageAsync(double voltage, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetCurrentAsync(double current, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> ApplyAsync(double voltage, double current, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetProtectionAsync(double overVoltage, double overCurrent, CancellationToken ct = default) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
