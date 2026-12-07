using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Mock;

public sealed class MockHardwareState
{
    private readonly object _sync = new();
    private readonly Random _rng = new();
    private bool _lastPowerState;
    private int _powerCycle;
    private double _pressureWalk;
    private double _electricWalk;
    private double _tempWalk;
    private double _humidityWalk;
    private double _atmosphereWalk;

    public bool CleanerPoweredOn { get; set; }
    public bool Channel1Closed { get; set; } // true=关闭全开
    public bool Channel2Closed { get; set; } // true=关闭效率1
    public bool RedLightOn { get; set; }
    public bool GreenLightOn { get; set; }
    public PressureUnit CurrentUnit { get; set; } = PressureUnit.KPa;
    public double RatedVoltage { get; set; } = 220.0;

    /// <summary>
    /// 每次上电视为一个独立批次：递增批号并清空随机游走，
    /// 让同一档位在连续多次演示测试中得到略有差异的数据，而不是每次都完全相同。
    /// </summary>
    private void RefreshPowerCycle()
    {
        if (CleanerPoweredOn == _lastPowerState) return;
        _lastPowerState = CleanerPoweredOn;
        if (!CleanerPoweredOn) return;

        _powerCycle++;
        _pressureWalk = 0;
        _electricWalk = 0;
    }

    /// <summary>同步上电状态变化；即使当前未上电也要调用，确保下次上电时换新批次。</summary>
    internal void SyncPowerState()
    {
        lock (_sync)
        {
            RefreshPowerCycle();
        }
    }

    /// <summary>压力读数系数：批次偏置 + 缓慢正弦漂移 + 随机游走，整体控制在 ±2% 内。</summary>
    internal double NextPressureFactor()
    {
        lock (_sync)
        {
            RefreshPowerCycle();
            _pressureWalk = Math.Clamp(_pressureWalk * 0.9 + (_rng.NextDouble() - 0.5) * 0.006, -0.012, 0.012);
            double cycleBias = ((_powerCycle * 37 % 9) - 4) * 0.003;
            double wave = Math.Sin(DateTime.UtcNow.TimeOfDay.TotalSeconds / 45.0 + _powerCycle) * 0.004;
            return 1.0 + cycleBias + wave + _pressureWalk;
        }
    }

    /// <summary>电参数系数：批次偏置 + 小幅周期波动 + 随机游走，整体控制在 ±2.5% 内。</summary>
    internal double NextElectricFactor()
    {
        lock (_sync)
        {
            RefreshPowerCycle();
            _electricWalk = Math.Clamp(_electricWalk * 0.92 + (_rng.NextDouble() - 0.5) * 0.008, -0.015, 0.015);
            double cycleBias = ((_powerCycle * 53 % 11) - 5) * 0.0022;
            double wave = Math.Sin(DateTime.UtcNow.TimeOfDay.TotalSeconds / 30.0 + _powerCycle * 1.7) * 0.005;
            return 1.0 + cycleBias + wave + _electricWalk;
        }
    }

    /// <summary>环境读数：温度/湿度/气压按分钟级缓慢漂移，叠加小幅随机游走。</summary>
    internal EnvironmentReading NextEnvironment()
    {
        lock (_sync)
        {
            RefreshPowerCycle();
            double seconds = DateTime.UtcNow.TimeOfDay.TotalSeconds;
            _tempWalk = Math.Clamp(_tempWalk * 0.96 + (_rng.NextDouble() - 0.5) * 0.03, -0.25, 0.25);
            _humidityWalk = Math.Clamp(_humidityWalk * 0.96 + (_rng.NextDouble() - 0.5) * 0.12, -1.0, 1.0);
            _atmosphereWalk = Math.Clamp(_atmosphereWalk * 0.97 + (_rng.NextDouble() - 0.5) * 0.02, -0.08, 0.08);

            double temperature = 21.5 + Math.Sin(seconds / 600.0) * 0.7 + _tempWalk;
            double humidity = 58.0 + Math.Sin(seconds / 840.0 + 1.2) * 2.6 + _humidityWalk;
            double atmosphere = 101.4 + Math.Sin(seconds / 1100.0) * 0.12 + _atmosphereWalk;
            return new EnvironmentReading(
                Math.Round(temperature, 1),
                Math.Round(humidity, 1),
                Math.Round(atmosphere, 2),
                "Mock",
                EnvironmentDataQuality.Mock);
        }
    }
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
        _state.SyncPowerState();
        if (!_state.CleanerPoweredOn) return Task.FromResult<double?>(0.0);

        double baseKpa = (_state.Channel1Closed, _state.Channel2Closed) switch
        {
            (false, true) => 1.85,  // 全开
            (true, false) => 11.20, // 效率1
            (true, true) => 16.80,  // 全闭真空度
            _ => 2.10
        };
        double noise = (_rng.NextDouble() - 0.5) * 0.04;
        double value = baseKpa * _state.NextPressureFactor() + noise;
        return Task.FromResult<double?>(Math.Round(value, 3));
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
        _state.SyncPowerState();
        double vol = _state.RatedVoltage + (_rng.NextDouble() - 0.5) * 0.8;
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

        double factor = _state.NextElectricFactor();
        double current = cur * factor + (_rng.NextDouble() - 0.5) * 0.03;
        double power = pow * factor + (_rng.NextDouble() - 0.5) * 3.0;
        double frequency = 50 + Math.Sin(DateTime.UtcNow.TimeOfDay.TotalSeconds / 20.0) * 0.02
                           + (_rng.NextDouble() - 0.5) * 0.02;
        return Task.FromResult<ElectricReading?>(new ElectricReading(
            Math.Round(vol, 2),
            Math.Round(current, 2),
            Math.Round(power, 2),
            Math.Round(frequency, 2)));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockTempHumiSensor : ITempHumiSensor
{
    private readonly MockHardwareState _state;
    public bool IsConnected { get; private set; }

    public MockTempHumiSensor(MockHardwareState state) => _state = state;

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
        => Task.FromResult<EnvironmentReading?>(_state.NextEnvironment());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
