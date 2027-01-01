using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 转速部分对齐老程序（A2_SDD4040_AD1 / frmTest.bgwReadRPM_Work / GetAverageTestHandP）。
/// </summary>
public class RpmAlignmentTests
{
    [Fact]
    public void ComputeRpm_MatchesLegacyIntegerFormula()
    {
        // (UInt16)(1000 * tmpRPM * 60 / iTime)
        Assert.Equal(3000, RpmCalculator.ComputeRpm(100, 2000));
        Assert.Equal(2000, RpmCalculator.ComputeRpm(50, 1500));
        // 整数截断：1000*10*60/1999 = 300.15 → 300
        Assert.Equal(300, RpmCalculator.ComputeRpm(10, 1999));
        Assert.Equal(0, RpmCalculator.ComputeRpm(0, 2000));
        Assert.Equal(0, RpmCalculator.ComputeRpm(10, 0));
    }

    [Fact]
    public void ApplyCalibration_UsesKRpm_WithIdentityForOne()
    {
        Assert.Equal(3000, RpmCalculator.ApplyCalibration(3000, 1.0));
        Assert.Equal(3150, RpmCalculator.ApplyCalibration(3000, 1.05));
        Assert.Equal(0, RpmCalculator.ApplyCalibration(0, 2.0));
        Assert.Equal(3000, RpmCalculator.ApplyCalibration(3000, 0));
    }

    [Fact]
    public void Sdd4040_Protocol_MatchesLegacyReadOnePulse()
    {
        // 老程序：01 03 01 34 00 01 + CRC
        byte[] cmd = Sdd4040RpmMeter.BuildReadPulseCommand(1);
        Assert.Equal(new byte[] { 0x01, 0x03, 0x01, 0x34, 0x00, 0x01 }, cmd[..6]);
        Assert.True(Crc16Helper.VerifyModbusCrc(cmd));

        // 响应：地址 01 / 功能 03 / 字节数 02 / 脉冲突发高 0B 低 B8 (3000) / CRC
        byte[] payload = { 0x01, 0x03, 0x02, 0x0B, 0xB8 };
        byte[] resp = Crc16Helper.AppendModbusCrc(payload);
        Assert.Equal(3000, Sdd4040RpmMeter.ParsePulseResponse(resp));
        Assert.Null(Sdd4040RpmMeter.ParsePulseResponse(new byte[] { 0x01, 0x03, 0x02, 0x00, 0x01, 0, 0 }));
        Assert.Null(Sdd4040RpmMeter.ParsePulseResponse(resp, expectedSlaveAddress: 2));
    }

    [Fact]
    public async Task Sdd4040_ReadRpmAsync_UsesMeasurementWindowAndPulseCount()
    {
        var channel = new ScriptedSerialChannel(
            Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x03, 0x02, 0x00, 0x64 })); // 100 pulses
        var meter = new Sdd4040RpmMeter(channel) { MeasurementWindowMs = 1 };
        await meter.ConnectAsync("COM9");
        int? rpm = await meter.ReadRpmAsync();
        Assert.NotNull(rpm);
        // 1ms 窗口：1000*100*60/1≈6,000,000（用实际 elapsed 校验公式区间；接近上限）
        Assert.True(rpm > 60000, $"rpm={rpm}");
        Assert.Equal(new byte[] { 0x01, 0x03, 0x01, 0x34, 0x00, 0x01 }, channel.LastRequest![..6]);
    }

    [Fact]
    public async Task Engine_Rpm_UsesLastBackgroundSampleAndKRpm()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            EnableAcPowerSource = true,
            TestVoltage = 220,
            EnableRpmSensor = true
        };
        var model = BuildOpenOnlyModel("RPM-ENGINE");
        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;
        var rpm = new FixedRpmMeter(18000);
        var profile = new CalibrationProfile { KRpm = 1.05 };

        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource,
            rpmMeter: rpm);
        engine.UpdateConfiguration(model, settings, profile);

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.True(rpm.ReadCount >= 1);
        Assert.Equal(18900, record!.Rpm);
    }

    [Fact]
    public async Task Engine_RpmDisabled_RecordsZeroAndDoesNotReadMeter()
    {
        await using var hw = new HardwareManager();
        var settings = new AppRuntimeSettings
        {
            UseMockHardware = true,
            EnableAcPowerSource = true,
            TestVoltage = 220,
            EnableRpmSensor = false
        };
        var model = BuildOpenOnlyModel("RPM-OFF");
        await hw.ApplySettingsAsync(settings, settings.TestVoltage);
        hw.MockState.CleanerPoweredOn = true;
        var rpm = new FixedRpmMeter(18000);
        var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource,
            rpmMeter: rpm);
        engine.UpdateConfiguration(model, settings, new CalibrationProfile());

        var record = await engine.RunSingleTestSequenceAsync(
            new ElectricReading(220, 3.45, 690, 50),
            new EnvironmentReading(20, 60, 101.3),
            CancellationToken.None);

        Assert.NotNull(record);
        Assert.Equal(0, record!.Rpm);
        Assert.Equal(0, rpm.ReadCount);
    }

    [Fact]
    public async Task HardwareManager_MockMode_ConnectsRpmWhenEnabled()
    {
        await using var hw = new HardwareManager();
        hw.MockState.Rpm = 23456;
        var errors = await hw.ApplySettingsAsync(
            new AppRuntimeSettings { UseMockHardware = true, EnableRpmSensor = true },
            220);
        Assert.Empty(errors);
        Assert.True(hw.Rpm.IsConnected);
        Assert.Equal(23456, await hw.Rpm.ReadRpmAsync());
    }

    private static VacuumModelSetting BuildOpenOnlyModel(string name)
    {
        var model = new VacuumModelSetting
        {
            ModelName = name,
            RotateVol = 220,
            RatedFrequencyHz = 50,
            FlowUnit = FlowUnit.LiterPerSecond,
            PowerSupplyType = PowerSupplyType.Ac,
            VoltageTolerancePct = 5,
            EnableOpenTest = true,
            EnableEta1Test = false,
            EnableEta2Test = false,
            EnableEta3Test = false,
            EnableVacTest = false,
            QTime = 1,
            OpenHosize = 50,
            NgTime = 1
        };
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.PowerLo = 0; limit.PowerHi = 1_000_000;
            limit.CurLo = 0; limit.CurHi = 1_000;
            limit.QLo = 0; limit.QHi = 1_000_000;
            limit.VacLo = 0; limit.VacHi = 1_000_000;
            limit.P2Lo = 0; limit.P2Hi = 1_000_000;
            limit.EfficLo = 0; limit.EfficHi = 1_000_000;
        }
        return model;
    }

    private sealed class FixedRpmMeter(int rpm) : IRpmMeter
    {
        private int _reads;
        public int ReadCount => Volatile.Read(ref _reads);
        public bool IsConnected => true;
        public Task ConnectAsync(string portName, CancellationToken ct = default) => Task.CompletedTask;
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<int?> ReadRpmAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult<int?>(rpm);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ScriptedSerialChannel(params byte[] response) : ISerialChannel
    {
        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = string.Empty;
        public byte[]? LastRequest { get; private set; }
        public event Action<string>? RawFrameLogged { add { } remove { } }
        public Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default)
        {
            IsOpen = true;
            PortName = portName;
            return Task.CompletedTask;
        }
        public Task CloseAsync() { IsOpen = false; return Task.CompletedTask; }
        public Task<byte[]?> SendAndReceiveBytesAsync(byte[] request, int expectedMinBytes, int initialDelayMs = 40, int timeoutMs = 600, CancellationToken ct = default, Func<byte[], int, int>? frameLengthResolver = null)
        {
            LastRequest = request;
            return Task.FromResult<byte[]?>(response);
        }
        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
