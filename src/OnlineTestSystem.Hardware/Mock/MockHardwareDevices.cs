using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Mock;

/// <summary>四缸堵孔机型的气路状态：每个测量工况只留一个孔通气，全堵为全部气缸伸出。</summary>
public enum MockAirflowState
{
    Unknown = 0,
    Open,
    Eta1,
    Eta2,
    Eta3,
    Vacuum
}

public sealed class MockHardwareState
{
    private readonly object _sync = new();
    private bool _lastPowerState;
    private int _powerCycle;
    private double _pressureWalk;
    private double _electricWalk;
    private double _tempWalk;
    private double _humidityWalk;
    private double _atmosphereWalk;

    public bool CleanerPoweredOn { get; set; }

    // ── IO 模块仿真状态（16 出 8 入）──
    /// <summary>当前通道映射：仿真按映射识别气缸/指示灯通道，跟随系统设置变化。</summary>
    public IoChannelMapping IoMap { get; set; } = IoChannelMapping.Default;

    private readonly bool[] _ioOutputs = new bool[IoChannelMapping.OutputChannelCount];
    private readonly bool[] _ioInputs = new bool[IoChannelMapping.InputChannelCount];

    public bool IsOutputOn(int channel)
        => channel >= 1 && channel <= _ioOutputs.Length && _ioOutputs[channel - 1];

    public void SetOutput(int channel, bool on)
    {
        if (channel >= 1 && channel <= _ioOutputs.Length)
        {
            _ioOutputs[channel - 1] = on;
            // 只有供电继电器通道变化才联动产品上电状态；气缸/灯通道不能改写手动置位的仿真状态。
            if (channel == IoMap.AcSupply || channel == IoMap.DcSupply)
                SyncSupplyPowerFromRelays();
        }
    }

    public bool[] GetOutputs() => (bool[])_ioOutputs.Clone();

    public void SetAllOutputs(bool on)
    {
        Array.Fill(_ioOutputs, on);
        SyncSupplyPowerFromRelays();
    }

    public void SetOutputMask(int mask)
    {
        for (int i = 0; i < _ioOutputs.Length; i++) _ioOutputs[i] = ((mask >> i) & 1) != 0;
        SyncSupplyPowerFromRelays();
    }

    /// <summary>
    /// 旧版供电口径的仿真联动：产品上电只由供电继电器决定——
    /// 交流继电器闭合即接通市电；直流继电器闭合且 PSU 输出开才给产品上电。
    /// </summary>
    public void SyncSupplyPowerFromRelays()
    {
        bool acRelay = IsOutputOn(IoMap.AcSupply);
        bool dcRelay = IsOutputOn(IoMap.DcSupply);
        CleanerPoweredOn = acRelay || (dcRelay && PowerSupplyOutputOn);
    }

    public bool IsInputActive(int channel)
        => channel >= 1 && channel <= _ioInputs.Length && _ioInputs[channel - 1];

    public void SetInput(int channel, bool active)
    {
        if (channel >= 1 && channel <= _ioInputs.Length) _ioInputs[channel - 1] = active;
    }

    public bool[] GetInputs() => (bool[])_ioInputs.Clone();

    // 语义化访问（按当前映射取通道，供仿真读数与测试使用）
    public bool OpenCylinderOn { get => IsOutputOn(IoMap.OpenCylinder); set => SetOutput(IoMap.OpenCylinder, value); }
    public bool EtaCylinderOn { get => IsOutputOn(IoMap.EtaCylinder); set => SetOutput(IoMap.EtaCylinder, value); }
    public bool EtaCylinder2On { get => IsOutputOn(IoMap.EtaCylinder2); set => SetOutput(IoMap.EtaCylinder2, value); }
    public bool EtaCylinder3On { get => IsOutputOn(IoMap.EtaCylinder3); set => SetOutput(IoMap.EtaCylinder3, value); }

    /// <summary>
    /// 由气缸输出还原当前气路状态：
    /// 四缸机型（true = 伸出 = 堵孔）：恰好三只堵、留一只通气对应全开/效率1/效率2/效率3；四只全堵对应真空（全闭）。
    /// 两孔位机型（只用 Y3/Y4，Y9/Y10 空闲保持 OFF）：全开 = (OFF,OFF)、效率1 = (ON,ON)、全闭 = (ON,OFF)。
    /// </summary>
    public MockAirflowState AirflowState => (OpenCylinderOn, EtaCylinderOn, EtaCylinder2On, EtaCylinder3On) switch
    {
        // 两孔位机型实机组合（Y9/Y10 空闲为 OFF）
        (false, false, false, false) => MockAirflowState.Open,
        (true, true, false, false) => MockAirflowState.Eta1,
        (true, false, false, false) => MockAirflowState.Vacuum,
        // 四缸堵孔机型组合
        (false, true, true, true) => MockAirflowState.Open,
        (true, false, true, true) => MockAirflowState.Eta1,
        (true, true, false, true) => MockAirflowState.Eta2,
        (true, true, true, false) => MockAirflowState.Eta3,
        (true, true, true, true) => MockAirflowState.Vacuum,
        _ => MockAirflowState.Unknown
    };
    public bool RedLightOn { get => IsOutputOn(IoMap.RedLight); set => SetOutput(IoMap.RedLight, value); }
    public bool GreenLightOn { get => IsOutputOn(IoMap.GreenLight); set => SetOutput(IoMap.GreenLight, value); }
    public bool YellowLightOn { get => IsOutputOn(IoMap.YellowLight); set => SetOutput(IoMap.YellowLight, value); }

    public bool Input1Active { get => IsInputActive(1); set => SetInput(1, value); }
    public bool Input2Active { get => IsInputActive(2); set => SetInput(2, value); }
    public bool Input3Active { get => IsInputActive(3); set => SetInput(3, value); }
    public bool Input4Active { get => IsInputActive(4); set => SetInput(4, value); }
    public bool Input5Active { get => IsInputActive(5); set => SetInput(5, value); }
    public bool Input6Active { get => IsInputActive(6); set => SetInput(6, value); }
    public bool Input7Active { get => IsInputActive(7); set => SetInput(7, value); }
    public bool Input8Active { get => IsInputActive(8); set => SetInput(8, value); }

    public IoChannelMode[] IoChannelModes { get; } = new IoChannelMode[IoChannelMapping.OutputChannelCount];
    public double IoCommTimeoutSeconds { get; set; }
    public int IoInputUploadMode { get; set; }
    public PressureUnit CurrentUnit { get; set; } = PressureUnit.KPa;
    public double RatedVoltage { get; set; } = 220.0;

    /// <summary>模拟转速（RPM）；启用转速采集时返回该值。</summary>
    public int Rpm { get; set; } = 26000;

    // 直流电源仿真状态
    public double PowerSupplyVoltageSetpoint { get; set; }
    public double PowerSupplyCurrentSetpoint { get; set; }
    public double PowerSupplyOverVoltage { get; set; }
    public double PowerSupplyOverCurrent { get; set; }
    public bool PowerSupplyOutputOn { get; set; }

    // 变频电源（PA63000）仿真状态
    public double AcFrequencySetpoint { get; set; } = 50.0;
    public double AcVoltageSetpoint { get; set; }
    public double AcMaxCurrent { get; set; } = 30.0;
    public bool AcOutputOn { get; set; }
    public bool AcHighRange { get; set; }
    public bool AcPowerFault { get; set; }
    public bool AcCurrentOverload { get; set; }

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
            _pressureWalk = Math.Clamp(_pressureWalk * 0.9 + (Random.Shared.NextDouble() - 0.5) * 0.006, -0.012, 0.012);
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
            _electricWalk = Math.Clamp(_electricWalk * 0.92 + (Random.Shared.NextDouble() - 0.5) * 0.008, -0.015, 0.015);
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
            _tempWalk = Math.Clamp(_tempWalk * 0.96 + (Random.Shared.NextDouble() - 0.5) * 0.03, -0.25, 0.25);
            _humidityWalk = Math.Clamp(_humidityWalk * 0.96 + (Random.Shared.NextDouble() - 0.5) * 0.12, -1.0, 1.0);
            _atmosphereWalk = Math.Clamp(_atmosphereWalk * 0.97 + (Random.Shared.NextDouble() - 0.5) * 0.02, -0.08, 0.08);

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
        if (channel is < 1 or > IoChannelMapping.OutputChannelCount) return Task.FromResult(false);
        _state.SetOutput(channel, on);
        return Task.FromResult(true);
    }

    public Task<bool> SetAllOffAsync(CancellationToken ct = default)
        => SetAllAsync(false, ct);

    public Task<bool> SetAllAsync(bool on, CancellationToken ct = default)
    {
        _state.SetAllOutputs(on);
        return Task.FromResult(true);
    }

    public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default)
    {
        if (bitmask is < 0 or > 0xFFFF) return Task.FromResult(false);
        _state.SetOutputMask(bitmask);
        return Task.FromResult(true);
    }

    public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default)
        => Task.FromResult<bool[]?>(_state.GetOutputs());

    public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default)
        => Task.FromResult<bool[]?>(_state.GetInputs());

    public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default)
    {
        if (channel is < 1 or > IoChannelMapping.OutputChannelCount)
            throw new ArgumentOutOfRangeException(nameof(channel), "Channel must be 1..16.");
        if (!Enum.IsDefined(mode)) return Task.FromResult(false);
        _state.IoChannelModes[channel - 1] = mode;
        return Task.FromResult(true);
    }

    public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default)
    {
        if (channel is < 1 or > IoChannelMapping.OutputChannelCount)
            throw new ArgumentOutOfRangeException(nameof(channel), "Channel must be 1..16.");
        return Task.FromResult<IoChannelMode?>(_state.IoChannelModes[channel - 1]);
    }

    public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds * 10 > ushort.MaxValue) return Task.FromResult(false);
        _state.IoCommTimeoutSeconds = seconds;
        return Task.FromResult(true);
    }

    public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default)
    {
        if (mode is < 0 or > ushort.MaxValue) return Task.FromResult(false);
        _state.IoInputUploadMode = mode;
        return Task.FromResult(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockPressureMeter : IPressureMeter
{
    private readonly MockHardwareState _state;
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

        double baseKpa = _state.AirflowState switch
        {
            MockAirflowState.Open => 1.85,     // 全开
            MockAirflowState.Eta1 => 11.20,    // 效率1
            MockAirflowState.Eta2 => 13.40,    // 效率2（孔径更小，真空度更高）
            MockAirflowState.Eta3 => 8.40,     // 效率3（孔径更大，真空度更低）
            MockAirflowState.Vacuum => 16.80,  // 全闭真空度
            _ => 2.10
        };
        double noise = (Random.Shared.NextDouble() - 0.5) * 0.04;
        double value = baseKpa * _state.NextPressureFactor() + noise;
        return Task.FromResult<double?>(Math.Round(value, 3));
    }

    /// <summary>模拟仪表内清零：恒成功（不改变模拟读数，训练/模拟模式保持原有气量曲线）。</summary>
    public Task<PressureZeroResult> ZeroModuleAsync(CancellationToken ct = default)
        => Task.FromResult(PressureZeroResult.Success("Mock pressure module zeroed."));

    public Task<string?> ReadFirmwareVersionAsync(CancellationToken ct = default)
        => Task.FromResult<string?>("DPG_V4.0.01.03 (MOCK)");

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
        double vol = _state.RatedVoltage + (Random.Shared.NextDouble() - 0.5) * 0.8;
        if (!_state.CleanerPoweredOn)
        {
            return Task.FromResult<ElectricReading?>(new ElectricReading(Math.Round(vol, 2), 0.00, 0.00, 50));
        }

        var (cur, pow) = _state.AirflowState switch
        {
            MockAirflowState.Open => (3.45, 690.0),    // 全开
            MockAirflowState.Eta1 => (3.08, 615.0),    // 效率1
            MockAirflowState.Eta2 => (2.95, 590.0),    // 效率2
            MockAirflowState.Eta3 => (3.20, 640.0),    // 效率3
            MockAirflowState.Vacuum => (2.45, 495.0),  // 全闭
            _ => (3.40, 680.0)
        };

        double factor = _state.NextElectricFactor();
        double current = cur * factor + (Random.Shared.NextDouble() - 0.5) * 0.03;
        double power = pow * factor + (Random.Shared.NextDouble() - 0.5) * 3.0;
        double frequency = 50 + Math.Sin(DateTime.UtcNow.TimeOfDay.TotalSeconds / 20.0) * 0.02
                           + (Random.Shared.NextDouble() - 0.5) * 0.02;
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

public sealed class MockPowerSupply : IPowerSupply
{
    private readonly MockHardwareState _state;
    public bool IsConnected { get; private set; }

    public MockPowerSupply(MockHardwareState state) => _state = state;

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

    public Task<PowerSupplyReading?> ReadAsync(CancellationToken ct = default)
    {
        if (!_state.PowerSupplyOutputOn)
        {
            return Task.FromResult<PowerSupplyReading?>(
                new PowerSupplyReading(0, 0, false, false, false, false, false, false, false));
        }

        double voltage = Math.Round(_state.PowerSupplyVoltageSetpoint, 2);
        double current = Math.Round(_state.PowerSupplyCurrentSetpoint, 3);
        return Task.FromResult<PowerSupplyReading?>(
            new PowerSupplyReading(voltage, current, true, false, true, false, false, false, false));
    }

    public Task<bool> SetVoltageAsync(double voltage, CancellationToken ct = default)
    {
        _state.PowerSupplyVoltageSetpoint = voltage;
        return Task.FromResult(true);
    }

    public Task<bool> SetCurrentAsync(double current, CancellationToken ct = default)
    {
        _state.PowerSupplyCurrentSetpoint = current;
        return Task.FromResult(true);
    }

    public Task<bool> ApplyAsync(double voltage, double current, CancellationToken ct = default)
    {
        _state.PowerSupplyVoltageSetpoint = voltage;
        _state.PowerSupplyCurrentSetpoint = current;
        return Task.FromResult(true);
    }

    public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
    {
        _state.PowerSupplyOutputOn = on;
        // 旧版口径：PSU 输出还要经直流供电继电器才到产品。
        _state.SyncSupplyPowerFromRelays();
        return Task.FromResult(true);
    }

    public Task<bool> SetProtectionAsync(double overVoltage, double overCurrent, CancellationToken ct = default)
    {
        _state.PowerSupplyOverVoltage = overVoltage;
        _state.PowerSupplyOverCurrent = overCurrent;
        return Task.FromResult(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockAcPowerSource : IAcPowerSource
{
    private readonly MockHardwareState _state;
    public bool IsConnected { get; private set; }

    public MockAcPowerSource(MockHardwareState state) => _state = state;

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

    public Task<AcPowerReading?> ReadAsync(CancellationToken ct = default)
    {
        if (!_state.AcOutputOn)
        {
            return Task.FromResult<AcPowerReading?>(new AcPowerReading(
                0, 0, 0, 0, 0, 0, 0, 0,
                IsOutputOn: false,
                IsCurrentOverload: _state.AcCurrentOverload,
                IsPowerFault: _state.AcPowerFault,
                IsHighRange: _state.AcHighRange));
        }

        double voltage = Math.Round(_state.AcVoltageSetpoint, 1);
        double current = Math.Round(Math.Min(Math.Max(_state.AcMaxCurrent, 0), 1.25), 3);
        double apparentPower = Math.Round(voltage * current, 1);
        const double powerFactor = 0.98;
        return Task.FromResult<AcPowerReading?>(new AcPowerReading(
            VoltageRms: voltage,
            CurrentRms: current,
            VoltagePeak: Math.Round(voltage * 1.414, 1),
            CurrentPeak: Math.Round(current * 1.414, 3),
            ApparentPower: apparentPower,
            ActivePower: Math.Round(apparentPower * powerFactor, 1),
            PowerFactor: powerFactor,
            Frequency: Math.Round(_state.AcFrequencySetpoint, 1),
            IsOutputOn: true,
            IsCurrentOverload: _state.AcCurrentOverload,
            IsPowerFault: _state.AcPowerFault,
            IsHighRange: _state.AcHighRange));
    }

    public Task<bool> SetFrequencyAsync(double hertz, CancellationToken ct = default)
    {
        if (!double.IsFinite(hertz) || hertz < 45.0 || hertz > 120.0) return Task.FromResult(false);
        _state.AcFrequencySetpoint = hertz;
        return Task.FromResult(true);
    }

    public Task<bool> SetVoltageAsync(double volts, CancellationToken ct = default)
    {
        if (!double.IsFinite(volts) || volts < 0 || volts > 300.0) return Task.FromResult(false);
        _state.AcVoltageSetpoint = volts;
        // 自动档：设定电压 >= 150V 切高档，否则低档
        _state.AcHighRange = volts >= 150.0;
        return Task.FromResult(true);
    }

    public Task<bool> SetHighRangeVoltageAsync(double volts, CancellationToken ct = default)
    {
        if (!double.IsFinite(volts) || volts < 0 || volts > 300.0) return Task.FromResult(false);
        _state.AcVoltageSetpoint = volts;
        _state.AcHighRange = true;
        return Task.FromResult(true);
    }

    public Task<bool> SetMaxCurrentAsync(double amps, CancellationToken ct = default)
    {
        if (!double.IsFinite(amps) || amps < 0 || amps > 30.0) return Task.FromResult(false);
        _state.AcMaxCurrent = amps;
        return Task.FromResult(true);
    }

    public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
    {
        _state.AcOutputOn = on;
        // 仿真联动：变频电源输出即产品供电，输出开/关对应产品上电/下电
        _state.CleanerPoweredOn = on;
        return Task.FromResult(true);
    }

    public Task<bool> ClearFaultAsync(CancellationToken ct = default)
    {
        _state.AcPowerFault = false;
        _state.AcCurrentOverload = false;
        return Task.FromResult(true);
    }

    public Task<uint?> ReadSerialNumberAsync(CancellationToken ct = default)
        => Task.FromResult<uint?>(63001u);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class MockRpmMeter : OnlineTestSystem.Core.Interfaces.IRpmMeter
{
    private readonly MockHardwareState _state;
    public MockRpmMeter(MockHardwareState state) => _state = state;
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
    public Task<int?> ReadRpmAsync(CancellationToken ct = default)
        => Task.FromResult<int?>(_state.Rpm);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
