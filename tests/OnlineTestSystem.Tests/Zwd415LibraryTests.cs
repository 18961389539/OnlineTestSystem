using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// ZWD414B/415/416 单相变送器完整 Modbus 寄存器库测试：
/// 验证 FC03/FC10 组帧、大端浮点编解码、各数据单元与配置寄存器地址/换算。
/// </summary>
public class Zwd415LibraryTests
{
    private static async Task<(Zwd415ElectricMeter Meter, FakeChannel Channel)> ConnectAsync(params byte[]?[] responses)
    {
        var channel = new FakeChannel().Enqueue(responses);
        var meter = new Zwd415ElectricMeter(channel);
        await meter.ConnectAsync("COM2");
        channel.Requests.Clear();
        return (meter, channel);
    }

    private static byte[] ReadResponse(byte slave, ushort[] registers)
    {
        var payload = new byte[3 + registers.Length * 2];
        payload[0] = slave;
        payload[1] = 0x03;
        payload[2] = (byte)(registers.Length * 2);
        for (int i = 0; i < registers.Length; i++)
        {
            payload[3 + i * 2] = (byte)(registers[i] >> 8);
            payload[4 + i * 2] = (byte)(registers[i] & 0xFF);
        }
        return Crc16Helper.AppendModbusCrc(payload);
    }

    private static byte[] WriteResponse(byte slave, ushort address, int count)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave, 0x10,
            (byte)(address >> 8), (byte)(address & 0xFF),
            (byte)(count >> 8), (byte)(count & 0xFF)
        });

    private static ushort[] Concat(params ushort[][] parts)
        => parts.SelectMany(x => x).ToArray();

    [Fact]
    public async Task ReadBasicAsync_SendsFc03ForTenRegisters_AndParsesFiveFloats()
    {
        ushort[] registers = Concat(
            Zwd415ElectricMeter.EncodeFloat(220.5),
            Zwd415ElectricMeter.EncodeFloat(3.25),
            Zwd415ElectricMeter.EncodeFloat(716.6),
            Zwd415ElectricMeter.EncodeFloat(0.987),
            Zwd415ElectricMeter.EncodeFloat(50.0));
        var (meter, channel) = await ConnectAsync(ReadResponse(2, registers));
        await using var _ = meter;

        Zwd415BasicMeasurement? basic = await meter.ReadBasicAsync();

        Assert.NotNull(basic);
        Assert.Equal(220.5, basic!.Voltage, 1);
        Assert.Equal(3.25, basic.Current, 2);
        Assert.Equal(716.6, basic.ActivePower, 1);
        Assert.Equal(0.987, basic.PowerFactor, 3);
        Assert.Equal(50.0, basic.Frequency, 1);
        Assert.Equal(
            Crc16Helper.AppendModbusCrc(new byte[] { 2, 0x03, 0x10, 0x00, 0x00, 0x0A }),
            channel.Requests.Single());
    }

    [Fact]
    public async Task ReadExtraAsync_ReadsReactivePowerAndEnergyBlocksAtDocumentedAddresses()
    {
        var (meter, channel) = await ConnectAsync(
            ReadResponse(2, Zwd415ElectricMeter.EncodeFloat(12.5)),                    // 0x100A 无功功率
            ReadResponse(2, Concat(                                                    // 0x100E 电能 + 0x1010 时间
                Zwd415ElectricMeter.EncodeFloat(1234.5),
                Zwd415ElectricMeter.EncodeFloat(56.0))));
        await using var _ = meter;

        Zwd415ExtraMeasurement? extra = await meter.ReadExtraAsync();

        Assert.NotNull(extra);
        Assert.Equal(12.5, extra!.ReactivePower, 1);
        Assert.Equal(1234.5, extra.ActiveEnergyWh, 1);
        Assert.Equal(56.0, extra.AccumulatedMinutes, 1);
        Assert.Equal(
            Crc16Helper.AppendModbusCrc(new byte[] { 2, 0x03, 0x10, 0x0A, 0x00, 0x02 }),
            channel.Requests[0]);
        Assert.Equal(
            Crc16Helper.AppendModbusCrc(new byte[] { 2, 0x03, 0x10, 0x0E, 0x00, 0x04 }),
            channel.Requests[1]);
    }

    [Fact]
    public async Task ReadWaveformComponentsAsync_ReadsTwelveRegistersFrom0x1030()
    {
        ushort[] registers = Concat(
            Zwd415ElectricMeter.EncodeFloat(1.5),   // 电压 AC
            Zwd415ElectricMeter.EncodeFloat(2.5),   // 电压 DC
            Zwd415ElectricMeter.EncodeFloat(3.0),   // 电压 RMS
            Zwd415ElectricMeter.EncodeFloat(0.5),   // 电流 AC
            Zwd415ElectricMeter.EncodeFloat(0.25),  // 电流 DC
            Zwd415ElectricMeter.EncodeFloat(0.6));  // 电流 RMS
        var (meter, channel) = await ConnectAsync(ReadResponse(2, registers));
        await using var _ = meter;

        Zwd415WaveformComponents? waveform = await meter.ReadWaveformComponentsAsync();

        Assert.NotNull(waveform);
        Assert.Equal(1.5, waveform!.VoltageAc, 2);
        Assert.Equal(2.5, waveform.VoltageDc, 2);
        Assert.Equal(3.0, waveform.VoltageRms, 2);
        Assert.Equal(0.5, waveform.CurrentAc, 2);
        Assert.Equal(0.25, waveform.CurrentDc, 2);
        Assert.Equal(0.6, waveform.CurrentRms, 2);
        Assert.Equal(
            Crc16Helper.AppendModbusCrc(new byte[] { 2, 0x03, 0x10, 0x30, 0x00, 0x0C }),
            channel.Requests.Single());
    }

    [Fact]
    public async Task ReadAllAsync_ToleratesUnsupportedWaveformOnOldFirmware()
    {
        var (meter, _) = await ConnectAsync(
            ReadResponse(2, Concat(
                Zwd415ElectricMeter.EncodeFloat(220), Zwd415ElectricMeter.EncodeFloat(2),
                Zwd415ElectricMeter.EncodeFloat(440), Zwd415ElectricMeter.EncodeFloat(1),
                Zwd415ElectricMeter.EncodeFloat(50))),
            ReadResponse(2, Zwd415ElectricMeter.EncodeFloat(0)),                         // 无功
            ReadResponse(2, Concat(Zwd415ElectricMeter.EncodeFloat(10), Zwd415ElectricMeter.EncodeFloat(1))),
            null);                                                                       // 0x1030 旧固件无应答
        await using var __ = meter;

        Zwd415Readings? readings = await meter.ReadAllAsync();

        Assert.NotNull(readings);
        Assert.Equal(220, readings!.Voltage, 1);
        Assert.Equal(10, readings.ActiveEnergyWh, 1);
        Assert.Null(readings.Waveform);
    }

    [Fact]
    public async Task ReadConfigurationAsync_ReadsEveryConfigRegister()
    {
        var (meter, channel) = await ConnectAsync(
            ReadResponse(2, Concat(Zwd415ElectricMeter.EncodeFloat(250), Zwd415ElectricMeter.EncodeFloat(10))),     // 报警上下限
            ReadResponse(2, Concat(Zwd415ElectricMeter.EncodeFloat(300), Zwd415ElectricMeter.EncodeFloat(0))),      // DA 上下限
            ReadResponse(2, Concat(Zwd415ElectricMeter.EncodeFloat(1), Zwd415ElectricMeter.EncodeFloat(2))),        // 电压/电流倍率
            ReadResponse(2, new ushort[] { 5 }),      // 0x1F51 地址
            ReadResponse(2, new ushort[] { 5 }),      // 0x1F52 波特率代码 5 → 9600
            ReadResponse(2, new ushort[] { 1 }),      // 0x1F53 零点报警允许
            ReadResponse(2, new ushort[] { 1 }),      // 0x1F55 电能累计中
            ReadResponse(2, new ushort[] { 3 }),      // 0x1F56 报警延时
            ReadResponse(2, new ushort[] { 0x0000, 0x0003 }), // 0x1F80 报警对象 电压|电流
            ReadResponse(2, new ushort[] { 0x0000, 0x0004 }), // 0x1F82 DA 对象 有功功率
            ReadResponse(2, new ushort[] { 2 }));     // 0x1F60 测量模式 RMS
        await using var _ = meter;

        Zwd415Configuration? config = await meter.ReadConfigurationAsync();

        Assert.NotNull(config);
        Assert.Equal(new Zwd415Limits(250, 10), config!.AlarmLimits);
        Assert.Equal(new Zwd415Limits(300, 0), config.AnalogOutputLimits);
        Assert.Equal(new Zwd415Ratios(1, 2), config.Ratios);
        Assert.Equal(5, config.CommunicationAddress);
        Assert.Equal(5, config.BaudRateCode);
        Assert.True(config.ZeroAlarmEnabled);
        Assert.True(config.EnergyAccumulating);
        Assert.Equal(3, config.AlarmDelay);
        Assert.Equal(Zwd415AlarmTarget.Voltage | Zwd415AlarmTarget.Current, config.AlarmObject);
        Assert.Equal(Zwd415AlarmTarget.ActivePower, config.AnalogOutputObject);
        Assert.Equal(Zwd415MeasurementMode.Rms, config.MeasurementMode);

        // 配置读取应全部走 FC03，且地址序列与手册一致
        Assert.All(channel.Requests, req => Assert.Equal(0x03, req[1]));
        ushort[] addresses = channel.Requests.Select(req => (ushort)((req[2] << 8) | req[3])).ToArray();
        Assert.Equal(
            new ushort[]
            {
                Zwd415ElectricMeter.RegAlarmHigh, Zwd415ElectricMeter.RegAnalogOutputHigh,
                Zwd415ElectricMeter.RegVoltageRatio, Zwd415ElectricMeter.RegCommunicationAddress,
                Zwd415ElectricMeter.RegBaudRate, Zwd415ElectricMeter.RegZeroAlarmEnabled,
                Zwd415ElectricMeter.RegEnergyCommand, Zwd415ElectricMeter.RegAlarmDelay,
                Zwd415ElectricMeter.RegAlarmObject, Zwd415ElectricMeter.RegAnalogOutputObject,
                Zwd415ElectricMeter.RegMeasurementMode
            },
            addresses);
    }

    [Fact]
    public async Task ReadConfigurationAsync_ToleratesUnsupportedAnalogOutputOption()
    {
        var (meter, _) = await ConnectAsync(
            ReadResponse(2, Concat(Zwd415ElectricMeter.EncodeFloat(250), Zwd415ElectricMeter.EncodeFloat(10))),
            null,                                                                 // no DA option: limits unanswered
            ReadResponse(2, Concat(Zwd415ElectricMeter.EncodeFloat(1), Zwd415ElectricMeter.EncodeFloat(2))),
            ReadResponse(2, new ushort[] { 5 }),
            ReadResponse(2, new ushort[] { 5 }),
            ReadResponse(2, new ushort[] { 1 }),
            ReadResponse(2, new ushort[] { 0 }),
            ReadResponse(2, new ushort[] { 3 }),
            ReadResponse(2, new ushort[] { 0x0000, 0x0003 }),
            null,                                                                 // 0x1F82 illegal address on no-DA unit
            ReadResponse(2, new ushort[] { 2 }));
        await using var _ = meter;

        Zwd415Configuration? config = await meter.ReadConfigurationAsync();

        Assert.NotNull(config);
        Assert.Null(config!.AnalogOutputLimits);
        Assert.Null(config.AnalogOutputObject);
        Assert.Equal(new Zwd415Limits(250, 10), config.AlarmLimits);
        Assert.Equal(new Zwd415Ratios(1, 2), config.Ratios);
        Assert.Equal(5, config.CommunicationAddress);
        Assert.Equal(Zwd415MeasurementMode.Rms, config.MeasurementMode);
    }

    [Fact]
    public async Task SetAlarmLimitsAsync_WritesHighAndLowAsOneFc10Block()
    {
        var (meter, channel) = await ConnectAsync(WriteResponse(2, Zwd415ElectricMeter.RegAlarmHigh, 4));
        await using var _ = meter;

        Assert.True(await meter.SetAlarmLimitsAsync(250.0, 10.0));

        ushort[] expectedRegisters = Concat(
            Zwd415ElectricMeter.EncodeFloat(250.0),
            Zwd415ElectricMeter.EncodeFloat(10.0));
        var payload = new byte[7 + 8];
        payload[0] = 2;
        payload[1] = 0x10;
        payload[2] = 0x19;
        payload[3] = 0x00;
        payload[4] = 0x00;
        payload[5] = 0x04;
        payload[6] = 0x08;
        for (int i = 0; i < 4; i++)
        {
            payload[7 + i * 2] = (byte)(expectedRegisters[i] >> 8);
            payload[8 + i * 2] = (byte)(expectedRegisters[i] & 0xFF);
        }
        Assert.Equal(Crc16Helper.AppendModbusCrc(payload), channel.Requests.Single());
    }

    [Fact]
    public async Task InvalidArguments_AreRejectedLocally_WithoutSendingFrames()
    {
        var (meter, channel) = await ConnectAsync();
        await using var _ = meter;

        Assert.False(await meter.SetAlarmLimitsAsync(double.NaN, 1));
        Assert.False(await meter.SetVoltageRatioAsync(0));
        Assert.False(await meter.SetCurrentRatioAsync(-1));
        Assert.False(await meter.SetCommunicationAddressAsync(0));
        Assert.False(await meter.SetCommunicationAddressAsync(256));
        Assert.False(await meter.SetBaudRateCodeAsync(8));
        Assert.False(await meter.SetAlarmObjectAsync((Zwd415AlarmTarget)0x20));
        Assert.False(await meter.SetAnalogOutputObjectAsync((Zwd415AlarmTarget)0x40));
        Assert.False(await meter.SendEnergyCommandAsync((Zwd415EnergyCommand)9));
        Assert.False(await meter.SetMeasurementModeAsync((Zwd415MeasurementMode)9));
        Assert.False(await meter.SetAlarmDelayAsync(-1));
        Assert.False(await meter.WriteRegistersAsync(0x1900, Array.Empty<ushort>()));
        Assert.False(await meter.WriteRegistersAsync(0x1900, new ushort[21]));
        Assert.Null(await meter.ReadHoldingRegistersAsync(0x1000, 0));
        Assert.Null(await meter.ReadHoldingRegistersAsync(0x1000, 126));
        Assert.Empty(channel.Requests);
    }

    [Fact]
    public async Task SetCommunicationAddressAsync_UpdatesSlaveAddressForSubsequentFrames()
    {
        var (meter, channel) = await ConnectAsync(
            WriteResponse(2, Zwd415ElectricMeter.RegCommunicationAddress, 1),   // 原地址 2 的写入应答
            ReadResponse(5, new ushort[] { 5 }));                                // 新地址 5 的读取应答
        await using var _ = meter;

        Assert.True(await meter.SetCommunicationAddressAsync(5));
        Assert.Equal(5, meter.SlaveAddress);
        Assert.Equal(5, await meter.ReadCommunicationAddressAsync());

        byte[] secondRequest = channel.Requests[1];
        Assert.Equal(5, secondRequest[0]);
        Assert.Equal(0x03, secondRequest[1]);
        Assert.Equal(0x1F, secondRequest[2]);
        Assert.Equal(0x51, secondRequest[3]);
    }

    [Fact]
    public async Task SetBaudRateCodeAsync_CompensatesFirmwareReadbackOffset()
    {
        var (meter, channel) = await ConnectAsync(
            WriteResponse(2, Zwd415ElectricMeter.RegBaudRate, 1),
            ReadResponse(2, new ushort[] { 7 }),   // 实测固件：写 5 回读 7
            WriteResponse(2, Zwd415ElectricMeter.RegBaudRate, 1),
            ReadResponse(2, new ushort[] { 5 }));  // 写 3 回读 5
        await using var _ = meter;

        Assert.True(await meter.SetBaudRateCodeAsync(5));
        Assert.Equal(4, channel.Requests.Count);
        Assert.Equal(0x03, channel.Requests[2][8]); // 修正后写入值 3
        Assert.Equal(0x00, channel.Requests[2][7]);
    }

    [Fact]
    public async Task SetAlarmObjectAndEnergyCommand_EncodeLongAndUInt16AsBigEndian()
    {
        var (meter, channel) = await ConnectAsync(
            WriteResponse(2, Zwd415ElectricMeter.RegAlarmObject, 2),
            WriteResponse(2, Zwd415ElectricMeter.RegEnergyCommand, 1),
            ReadResponse(2, new ushort[] { 1 }));
        await using var _ = meter;

        Assert.True(await meter.SetAlarmObjectAsync(Zwd415AlarmTarget.Voltage | Zwd415AlarmTarget.Frequency));
        Assert.True(await meter.SendEnergyCommandAsync(Zwd415EnergyCommand.Start));
        Assert.True(await meter.ReadEnergyAccumulatingAsync());
        Assert.Equal(3, channel.Requests.Count);

        // 请求 1：0x1F80 写 32 位长整型 0x00000011（电压|频率）；请求 2：0x1F55 写 1（启动累计）
        byte[] alarmWrite = channel.Requests[0];
        Assert.Equal(0x1F, alarmWrite[2]);
        Assert.Equal(0x80, alarmWrite[3]);
        Assert.Equal(0x00, alarmWrite[7]);
        Assert.Equal(0x00, alarmWrite[8]);
        Assert.Equal(0x00, alarmWrite[9]);
        Assert.Equal(0x11, alarmWrite[10]);

        byte[] energyWrite = channel.Requests[1];
        Assert.Equal(0x1F, energyWrite[2]);
        Assert.Equal(0x55, energyWrite[3]);
        Assert.Equal(0x00, energyWrite[7]);
        Assert.Equal(0x01, energyWrite[8]);
    }

    [Fact]
    public void EncodeDecodeFloat_RoundTripsBigEndianRegisters()
    {
        ushort[] registers = Zwd415ElectricMeter.EncodeFloat(220.5);
        Assert.True(Zwd415ElectricMeter.TryDecodeFloat(registers, 0, out double decoded));
        Assert.Equal(220.5, decoded, 1);

        Assert.False(Zwd415ElectricMeter.TryDecodeFloat(registers, 1, out _));
        Assert.False(Zwd415ElectricMeter.TryDecodeFloat(new ushort[] { 0x7FC0, 0x0000 }, 0, out _)); // NaN

        Assert.True(Zwd415ElectricMeter.TryGetBaudRate(5, out int baud));
        Assert.Equal(9600, baud);
        Assert.False(Zwd415ElectricMeter.TryGetBaudRate(8, out _));
    }

    private sealed class FakeChannel : ISerialChannel
    {
        private readonly Queue<byte[]?> _responses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public List<byte[]> Requests { get; } = new();

        public event Action<string>? RawFrameLogged;

        public FakeChannel Enqueue(params byte[]?[] responses)
        {
            foreach (byte[]? response in responses) _responses.Enqueue(response);
            return this;
        }

        public Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default)
        {
            PortName = portName;
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync()
        {
            IsOpen = false;
            return Task.CompletedTask;
        }

        public Task<byte[]?> SendAndReceiveBytesAsync(
            byte[] request, int expectedMinBytes, int initialDelayMs = 40, int timeoutMs = 600,
            CancellationToken ct = default, Func<byte[], int, int>? frameLengthResolver = null)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(request);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {Crc16Helper.BytesToHex(request)}");
            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : null);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
