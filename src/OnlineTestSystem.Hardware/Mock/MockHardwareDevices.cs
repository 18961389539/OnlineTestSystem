using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Mock;

public sealed class MockHardwareState
{
    public bool CleanerPoweredOn { get; set; }
    public bool Channel1Closed { get; set; } // true=关闭全开
    public bool Channel2Closed { get; set; } // true=关闭效率1
    public bool RedLightOn { get; set; }
    public bool GreenLightOn { get; set; }
    public PressureUnit CurrentUnit { get; set; } = PressureUnit.KPa;
    public double RatedVoltage { get; set; } = 220.0;
}

public sealed class MockIOController : IIOController
{
    private readonly MockHardwareState _state;
    public bool IsConnected { get; private set; }

    public MockIOController(MockHardwareState state) => _state = state;

    public Task ConnectAsync(string portName, CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
    {
        switch (channel)
        {
            case 1: _state.Channel1Closed = on; break;
            case 2: _state.Channel2Closed = on; break;
            case 3: _state.RedLightOn = on; break;
            case 4: _state.GreenLightOn = on; break;
        }
        return Task.FromResult(true);
    }

    public Task<bool> SetAllOffAsync(CancellationToken ct = default)
    {
        _state.Channel1Closed = false;
        _state.Channel2Closed = false;
        _state.RedLightOn = false;
        _state.GreenLightOn = false;
        return Task.FromResult(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockPressureMeter : IPressureMeter
{
    private readonly MockHardwareState _state;
    private readonly Random _rng = new();
    public bool IsConnected { get; private set; }

    public MockPressureMeter(MockHardwareState state) => _state = state;

    public Task ConnectAsync(string portName, CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task<double?> ReadPressureAsync(CancellationToken ct = default)
    {
        if (!_state.CleanerPoweredOn) return Task.FromResult<double?>(0.0);

        double baseKpa = (_state.Channel1Closed, _state.Channel2Closed) switch
        {
            (false, true) => 1.85,  // 全开
            (true, false) => 11.20, // 效率1
            (true, true) => 16.80,  // 全闭真空度
            _ => 2.10
        };
        double noise = (_rng.NextDouble() - 0.5) * 0.12;
        return Task.FromResult<double?>(Math.Round(baseKpa + noise, 3));
    }

    public Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default)
    {
        _state.CurrentUnit = unit;
        return Task.FromResult(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockElectricMeter : IElectricMeter
{
    private readonly MockHardwareState _state;
    private readonly Random _rng = new();
    public bool IsConnected { get; private set; }

    public MockElectricMeter(MockHardwareState state) => _state = state;

    public Task ConnectAsync(string portName, CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task<ElectricReading?> ReadAsync(CancellationToken ct = default)
    {
        double vol = _state.RatedVoltage + (_rng.NextDouble() - 0.5) * 0.6;
        if (!_state.CleanerPoweredOn)
        {
            return Task.FromResult<ElectricReading?>(new ElectricReading(Math.Round(vol, 2), 0.00, 0.00, 50));
        }

        var (cur, pow) = (_state.Channel1Closed, _state.Channel2Closed) switch
        {
            (false, true) => (3.45, 690.0), // 全开
            (true, false) => (3.08, 615.0), // 效率1
            (true, true) => (2.45, 495.0),  // 全闭
            _ => (3.40, 680.0)
        };
        cur += (_rng.NextDouble() - 0.5) * 0.04;
        pow += (_rng.NextDouble() - 0.5) * 4.0;
        return Task.FromResult<ElectricReading?>(new ElectricReading(Math.Round(vol, 2), Math.Round(cur, 2), Math.Round(pow, 2), 50));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockTempHumiSensor : ITempHumiSensor
{
    public bool IsConnected { get; private set; }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public Task<EnvironmentReading?> ReadAsync(CancellationToken ct = default)
        => Task.FromResult<EnvironmentReading?>(new EnvironmentReading(21.5, 58.0, 101.4));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
