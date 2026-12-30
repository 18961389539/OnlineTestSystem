using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Mock;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 交直流供电互锁（Y1 直流供电 / Y2 交流供电）与配方供电类型回归测试。
/// </summary>
public class SupplyInterlockTests
{
    [Fact]
    public void Mapping_SupplyHelpers_MapAcAndDc()
    {
        var map = IoChannelMapping.Default;

        Assert.Equal(2, map.SupplyChannel(PowerSupplyType.Ac));
        Assert.Equal(1, map.SupplyChannel(PowerSupplyType.Dc));
        Assert.Equal(1, map.OppositeSupplyChannel(PowerSupplyType.Ac));
        Assert.Equal(2, map.OppositeSupplyChannel(PowerSupplyType.Dc));
        Assert.True(map.IsSupplyChannel(1));
        Assert.True(map.IsSupplyChannel(2));
        Assert.False(map.IsSupplyChannel(3));
    }

    [Fact]
    public async Task Select_IsBreakBeforeMake_AndNeverBothOn()
    {
        var state = new MockHardwareState();
        var io = new DelegatingIoController(new MockIOController(state));
        var map = IoChannelMapping.Default;

        // 选直流：先断交流，再通直流
        Assert.True(await IoSupplyControl.SelectAsync(io, map, PowerSupplyType.Dc));
        Assert.True(state.IsOutputOn(map.DcPower));
        Assert.False(state.IsOutputOn(map.AcPower));
        int acOff = io.Calls.IndexOf((map.AcPower, false));
        int dcOn = io.Calls.IndexOf((map.DcPower, true));
        Assert.True(acOff >= 0 && dcOn >= 0 && acOff < dcOn);

        // 切回交流：先断直流，再通交流
        io.Calls.Clear();
        Assert.True(await IoSupplyControl.SelectAsync(io, map, PowerSupplyType.Ac));
        Assert.True(state.IsOutputOn(map.AcPower));
        Assert.False(state.IsOutputOn(map.DcPower));
        int dcOff = io.Calls.IndexOf((map.DcPower, false));
        int acOn = io.Calls.IndexOf((map.AcPower, true));
        Assert.True(dcOff >= 0 && acOn >= 0 && dcOff < acOn);
    }

    [Fact]
    public async Task TurnOffBoth_OpensDcAndAc()
    {
        var state = new MockHardwareState();
        state.SetOutput(1, true);
        state.SetOutput(2, true);
        var io = new MockIOController(state);

        Assert.True(await IoSupplyControl.TurnOffBothAsync(io, IoChannelMapping.Default));
        Assert.False(state.IsOutputOn(1));
        Assert.False(state.IsOutputOn(2));
    }

    [Fact]
    public void CopyValuesFrom_CopiesPowerSupplyType()
    {
        var source = new VacuumModelSetting { PowerSupplyType = PowerSupplyType.Dc };
        var target = new VacuumModelSetting();

        target.CopyValuesFrom(source);

        Assert.Equal(PowerSupplyType.Dc, target.PowerSupplyType);
    }

    [Fact]
    public async Task Engine_SelectsRecipeSupply_AndCutsBothAtEnd()
    {
        // 直流配方：开测按配方选通直流供电（先断交流），测试结束两路都断开
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            PowerSupplyType = PowerSupplyType.Dc,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var recording = new DelegatingIoController(hw.IO);
        var engine = new TestEngine(recording, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        // 开测时：先断交流供电（Y2），再通直流供电（Y1）
        int acOff = recording.Calls.IndexOf((2, false));
        int dcOn = recording.Calls.IndexOf((1, true));
        Assert.True(acOff >= 0 && dcOn >= 0 && acOff < dcOn);
        // 测试结束：两路供电均已断开
        Assert.False(hw.MockState.IsOutputOn(1));
        Assert.False(hw.MockState.IsOutputOn(2));
    }

    [Fact]
    public async Task Engine_Abort_CutsSupplyBeforeResettingCylinders()
    {
        // 效率气缸（Y4）置 ON 失败 → 开测已选通供电，步骤失败后中止流程先切断两路供电
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            PowerSupplyType = PowerSupplyType.Ac,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var failing = new FailOnChannelIoController(hw.IO, failChannel: 4);
        var engine = new TestEngine(failing, hw.Pressure, hw.Electric, hw.TempHumi);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        // 开测选通的是交流供电（Y2）
        Assert.Contains((2, true), failing.Calls);
        // 中止后两路供电都已断开
        Assert.False(hw.MockState.IsOutputOn(1));
        Assert.False(hw.MockState.IsOutputOn(2));
    }

    private class DelegatingIoController : IIOController
    {
        protected readonly IIOController Inner;

        public DelegatingIoController(IIOController inner) => Inner = inner;

        public List<(int Channel, bool On)> Calls { get; } = new();

        public bool IsConnected => Inner.IsConnected;

        public Task ConnectAsync(string portName, CancellationToken ct = default)
            => Inner.ConnectAsync(portName, ct);

        public Task DisconnectAsync() => Inner.DisconnectAsync();

        public virtual Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
        {
            Calls.Add((channel, on));
            return Inner.SetChannelAsync(channel, on, ct);
        }

        public Task<bool> SetAllOffAsync(CancellationToken ct = default) => Inner.SetAllOffAsync(ct);

        public Task<bool> SetAllAsync(bool on, CancellationToken ct = default) => Inner.SetAllAsync(on, ct);

        public Task<bool> SetBitmaskAsync(int bitmask, CancellationToken ct = default)
            => Inner.SetBitmaskAsync(bitmask, ct);

        public Task<bool[]?> ReadOutputsAsync(CancellationToken ct = default) => Inner.ReadOutputsAsync(ct);

        public Task<bool[]?> ReadInputsAsync(CancellationToken ct = default) => Inner.ReadInputsAsync(ct);

        public Task<bool> SetChannelModeAsync(int channel, IoChannelMode mode, CancellationToken ct = default)
            => Inner.SetChannelModeAsync(channel, mode, ct);

        public Task<IoChannelMode?> ReadChannelModeAsync(int channel, CancellationToken ct = default)
            => Inner.ReadChannelModeAsync(channel, ct);

        public Task<bool> SetCommTimeoutAsync(double seconds, CancellationToken ct = default)
            => Inner.SetCommTimeoutAsync(seconds, ct);

        public Task<bool> SetInputUploadAsync(int mode, CancellationToken ct = default)
            => Inner.SetInputUploadAsync(mode, ct);

        public ValueTask DisposeAsync() => Inner.DisposeAsync();
    }

    private sealed class FailOnChannelIoController : DelegatingIoController
    {
        private readonly int _failChannel;

        public FailOnChannelIoController(IIOController inner, int failChannel) : base(inner)
            => _failChannel = failChannel;

        public override Task<bool> SetChannelAsync(int channel, bool on, CancellationToken ct = default)
        {
            Calls.Add((channel, on));
            if (channel == _failChannel && on) return Task.FromResult(false);
            return Inner.SetChannelAsync(channel, on, ct);
        }
    }
}
