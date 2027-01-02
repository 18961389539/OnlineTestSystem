using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Mock;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 程控供电接入与配方供电类型回归测试。
/// </summary>
public class SupplyInterlockTests
{
    [Fact]
    public void CopyValuesFrom_CopiesPowerSupplyType()
    {
        var source = new VacuumModelSetting { PowerSupplyType = PowerSupplyType.Dc };
        var target = new VacuumModelSetting();

        target.CopyValuesFrom(source);

        Assert.Equal(PowerSupplyType.Dc, target.PowerSupplyType);
    }

    [Fact]
    public async Task Engine_DcRecipe_UsesPsuSetpointAndCutsOutputAtEnd()
    {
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
        var engine = new TestEngine(recording, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(220, hw.MockState.PowerSupplyVoltageSetpoint);
        Assert.False(hw.MockState.PowerSupplyOutputOn);
        // 旧版直流上电：PSU 输出 → 合直流供电继电器；交流继电器保持断开；测试结束两路都断开。
        Assert.Contains(recording.Calls, c => c.Channel == hw.MockState.IoMap.DcSupply && c.On);
        Assert.DoesNotContain(recording.Calls, c => c.Channel == hw.MockState.IoMap.AcSupply && c.On);
        Assert.False(hw.MockState.IsOutputOn(hw.MockState.IoMap.DcSupply));
        Assert.False(hw.MockState.IsOutputOn(hw.MockState.IoMap.AcSupply));
    }

    [Fact]
    public async Task Engine_Abort_CutsSupplyBeforeResettingCylinders()
    {
        // 效率气缸（Y4）置 ON 失败 → 开测已上电，步骤失败后中止流程先切断供电
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings { UseMockHardware = true };
        var model = new VacuumModelSetting
        {
            QTime = 1, OpenHosize = 50, RotateVol = 220, NgTime = 1,
            PowerSupplyType = PowerSupplyType.Ac,
            EnableOpenTest = true, EnableVacTest = false, LegacyDivideMaxHBy3 = true,
            // 启用效率2/3 按四孔位布局执行：全开步骤才会把 Y4 效率气缸置 ON（两孔位机型全开步骤 Y4=OFF）。
            EnableEta2Test = true, EnableEta3Test = true
        };

        await hw.ApplySettingsAsync(settings, model.RotateVol);
        hw.MockState.CleanerPoweredOn = true;

        var failing = new FailOnChannelIoController(hw.IO, failChannel: 4);
        var engine = new TestEngine(failing, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile(), new CalibrationProfile());
        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.Null(record);
        // 交流由 HEC-1110 程控输出后再合交流供电继电器；中止后电源输出与两路供电继电器都必须断开。
        Assert.Equal(220, hw.MockState.AcVoltageSetpoint);
        Assert.False(hw.MockState.AcOutputOn);
        Assert.Contains(failing.Calls, c => c.Channel == hw.MockState.IoMap.AcSupply && c.On);
        Assert.False(hw.MockState.IsOutputOn(hw.MockState.IoMap.AcSupply));
        Assert.False(hw.MockState.IsOutputOn(hw.MockState.IoMap.DcSupply));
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
