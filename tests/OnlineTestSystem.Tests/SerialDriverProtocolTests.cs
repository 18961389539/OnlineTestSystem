using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 串口驱动协议层测试：靠 <see cref="ISerialChannel"/> 注入假通道，
/// 不需要插硬件就能验证帧长推导、CRC、从站地址与重试行为。
/// </summary>
public class SerialDriverProtocolTests
{
    // ── 温湿度气压（毕达斯 BDSWL）─────────────────────────────────────────

    [Fact]
    public async Task Bdswl_ParsesStandardFifteenByteFrame()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(BuildBdswlFrame(25.5, 60.25, 101.3));
        await using var sensor = new BdswlTempHumiSensor(channel);

        var reading = await sensor.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(25.5, reading.Value.Temperature, 3);
        Assert.Equal(60.25, reading.Value.Humidity, 3);
        Assert.Equal(101.3, reading.Value.AtmosphericPressure, 3);
    }

    /// <summary>
    /// 设备实际返回 12 个数据字节（17 字节帧）时也必须能解析：
    /// 帧长按 resp[2] 自描述推导，不写死 15。
    /// </summary>
    [Fact]
    public async Task Bdswl_ParsesSeventeenByteFrameWithTwelveDataBytes()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(BuildBdswlFrame(25.5, 60.25, 101.3, dataBytes: 12));
        await using var sensor = new BdswlTempHumiSensor(channel);

        var reading = await sensor.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(101.3, reading.Value.AtmosphericPressure, 3);
    }

    [Fact]
    public async Task Bdswl_RejectsFrameFromAnotherSlave()
    {
        // 同一条总线上混入别的从站响应：功能码一样、CRC 也自洽，只有地址不同
        var channel = new FakeSerialChannel().EnqueueBytes(BuildBdswlFrame(25.5, 60.25, 101.3, address: 0x02));
        await using var sensor = new BdswlTempHumiSensor(channel);

        Assert.Null(await sensor.ReadAsync());
    }

    /// <summary>连接必须经过应答握手：收到合法帧才算已连接，无应答则关闭串口并抛错。</summary>
    [Fact]
    public async Task Bdswl_ConnectAsync_RequiresValidResponse()
    {
        var okChannel = new FakeSerialChannel().EnqueueBytes(BuildBdswlFrame(25.5, 60.25, 101.3));
        await using var okSensor = new BdswlTempHumiSensor(okChannel);
        await okSensor.ConnectAsync("COM9");
        Assert.True(okSensor.IsConnected);

        var deadChannel = new FakeSerialChannel();
        await using var deadSensor = new BdswlTempHumiSensor(deadChannel);
        await Assert.ThrowsAsync<InvalidOperationException>(() => deadSensor.ConnectAsync("COM9"));
        Assert.False(deadSensor.IsConnected);
    }

    [Fact]
    public async Task Bdswl_RejectsBadCrc()
    {
        var frame = BuildBdswlFrame(25.5, 60.25, 101.3);
        frame[^1] ^= 0xFF; // 破坏 CRC

        var channel = new FakeSerialChannel().EnqueueBytes(frame);
        await using var sensor = new BdswlTempHumiSensor(channel);

        Assert.Null(await sensor.ReadAsync());
    }

    /// <summary>单帧干扰后重试一次应当拿到值：这是现场最常见的「偶发读不到」。</summary>
    [Fact]
    public async Task Bdswl_RetriesOnceAfterEmptyResponse()
    {
        var channel = new FakeSerialChannel()
            .EnqueueBytes((byte[]?)null)
            .EnqueueBytes(BuildBdswlFrame(21.0, 55.0, 100.5));

        await using var sensor = new BdswlTempHumiSensor(channel);

        var reading = await sensor.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(2, channel.ByteSendCount);
    }

    [Fact]
    public async Task Bdswl_GivesUpAfterBoundedRetries()
    {
        var channel = new FakeSerialChannel().EnqueueBytes((byte[]?)null, (byte[]?)null);

        await using var sensor = new BdswlTempHumiSensor(channel);

        Assert.Null(await sensor.ReadAsync());
        Assert.Equal(2, channel.ByteSendCount); // 2 次上限，不会无限重试把单步拖住
    }

    // ── 电参数仪（青智 ZWD415）───────────────────────────────────────────

    [Fact]
    public async Task Zwd415_ParsesFourFloats()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(
            BuildZwd415Frame(voltage: 220.5f, current: 3.45f, power: 690.2f, frequency: 50.0f));

        await using var meter = new Zwd415ElectricMeter(channel);

        var reading = await meter.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(220.5, reading.Value.Voltage, 2);
        Assert.Equal(3.45, reading.Value.Current, 2);
        Assert.Equal(690.2, reading.Value.Power, 2);
        // 第 4 个字段是 0x1008 频率（保留两位小数），不是 0x1006 功率因数
        Assert.Equal(50.0, reading.Value.Frequency, 2);
    }

    [Fact]
    public async Task Zwd415_ParsesFrequencyFromReg0x1008_NotPowerFactorAndKeepsHundredths()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(
            BuildZwd415Frame(voltage: 220.5f, current: 3.45f, power: 690.2f, frequency: 50.03f,
                powerFactor: 0.98f));

        await using var meter = new Zwd415ElectricMeter(channel);

        var reading = await meter.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(50.03, reading.Value.Frequency, 2);
        Assert.NotEqual(0.98, reading.Value.Frequency, 2);
    }

    [Fact]
    public async Task Zwd415_KeepsFrequencyJitterBelowHundredth()
    {
        var channel = new FakeSerialChannel()
            .EnqueueBytes(BuildZwd415Frame(220.5f, 3.45f, 690.2f, 60.0027f, powerFactor: 0.98f))
            .EnqueueBytes(BuildZwd415Frame(220.5f, 3.45f, 690.2f, 60.0025f, powerFactor: 0.98f));
        await using var meter = new Zwd415ElectricMeter(channel);

        var first = await meter.ReadAsync();
        var second = await meter.ReadAsync();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(60.0027, first.Value.Frequency, 4);
        Assert.Equal(60.0025, second.Value.Frequency, 4);
        Assert.NotEqual(first.Value.Frequency, second.Value.Frequency);
    }

    [Fact]
    public async Task Zwd415_KeepsSubHundredthCurrentAndPowerJitter()
    {
        var channel = new FakeSerialChannel()
            .EnqueueBytes(BuildZwd415Frame(220.5f, 3.4411f, 690.251f, 60.0f, powerFactor: 0.98f))
            .EnqueueBytes(BuildZwd415Frame(220.5f, 3.4422f, 690.252f, 60.0f, powerFactor: 0.98f));
        await using var meter = new Zwd415ElectricMeter(channel);

        var first = await meter.ReadAsync();
        var second = await meter.ReadAsync();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(3.4411, first.Value.Current, 4);
        Assert.Equal(3.4422, second.Value.Current, 4);
        Assert.NotEqual(first.Value.Current, second.Value.Current);
        Assert.Equal(690.251, first.Value.Power, 4);
        Assert.Equal(690.252, second.Value.Power, 4);
    }

    [Fact]
    public async Task Zwd415_RejectsTruncatedFrame()
    {
        var frame = BuildZwd415Frame(220.5f, 3.45f, 690.2f, 50.0f);
        var truncated = frame[..19]; // 少 6 字节，不足以解析 4 个浮点

        var channel = new FakeSerialChannel().EnqueueBytes(truncated, truncated);
        await using var meter = new Zwd415ElectricMeter(channel);

        Assert.Null(await meter.ReadAsync());
    }

    [Fact]
    public async Task Zwd415_RejectsFrameFromAnotherSlave()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(
            BuildZwd415Frame(220.5f, 3.45f, 690.2f, 50.0f, address: 0x01));

        await using var meter = new Zwd415ElectricMeter(channel);

        Assert.Null(await meter.ReadAsync());
    }

    [Fact]
    public async Task Zwd415_DefaultSlaveIsTwo_RequestTargetsSlaveTwo()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(
            BuildZwd415Frame(220.5f, 3.45f, 690.2f, 50.0f));
        await using var meter = new Zwd415ElectricMeter(channel);

        Assert.Equal((byte)0x02, meter.SlaveAddress);

        var reading = await meter.ReadAsync();

        Assert.NotNull(reading);
        // FC03 读 0x1000 起 10 个寄存器，从站 2：02 03 10 00 00 0A C1 3E
        Assert.Equal(Crc16Helper.HexToBytes("02031000000AC13E"), channel.LastRequest);
        // 帧长推导同样按从站 2 校验：从站 1 的响应头不被接受
        Assert.Equal(25, channel.LastFrameLengthResolver!([0x02, 0x03, 0x14], 3));
        Assert.Equal(0, channel.LastFrameLengthResolver!([0x01, 0x03, 0x14], 3));
    }

    [Fact]
    public async Task Zwd415_ConfiguredSlaveAddress_DrivesRequestAndResponseMatch()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(
            BuildZwd415Frame(220.5f, 3.45f, 690.2f, 50.0f, address: 0x05));
        await using var meter = new Zwd415ElectricMeter(channel);
        meter.SlaveAddress = 0x05;

        var reading = await meter.ReadAsync();

        Assert.NotNull(reading);
        // 05 03 10 00 00 0A C0 89
        Assert.Equal(Crc16Helper.HexToBytes("05031000000AC089"), channel.LastRequest);
    }

    // ── 两段式帧长推导 ────────────────────────────────────────────────────

    [Fact]
    public async Task Bdswl_UsesTwoStageFrameLengthResolver()
    {
        var channel = new FakeSerialChannel().EnqueueBytes(BuildBdswlFrame(25.5, 60.25, 101.3, dataBytes: 12));
        await using var sensor = new BdswlTempHumiSensor(channel);

        await sensor.ReadAsync();

        // 驱动必须把解析器交给通道，否则通道退回「等够 15 字节就取走」的截断行为
        Assert.NotNull(channel.LastFrameLengthResolver);

        // 12 个数据字节 → 3 + 12 + 2 = 17
        Assert.Equal(17, channel.LastFrameLengthResolver!([0x01, 0x03, 0x0C], 3));
        // 10 个数据字节 → 15
        Assert.Equal(15, channel.LastFrameLengthResolver!([0x01, 0x03, 0x0A], 3));
        // 从站地址不符：不认这一帧，返回 0 让上层判失败
        Assert.Equal(0, channel.LastFrameLengthResolver!([0x02, 0x03, 0x0C], 3));
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x03, 0x0A }, 10, 15)]
    [InlineData(new byte[] { 0x01, 0x03, 0x0C }, 10, 17)]
    [InlineData(new byte[] { 0x01, 0x03, 0x14 }, 20, 25)]
    public void TryPeekReadResponseLength_DerivesLengthFromHeader(byte[] header, int minDataBytes, int expected)
    {
        Assert.True(Crc16Helper.TryPeekReadResponseLength(header, minDataBytes, out int length, expectedSlaveAddress: 0x01));
        Assert.Equal(expected, length);
    }

    [Fact]
    public void TryPeekReadResponseLength_RejectsIncompleteOrMismatchedHeader()
    {
        // 不足 3 字节：连响应头都不完整
        Assert.False(Crc16Helper.TryPeekReadResponseLength(new byte[] { 0x01, 0x03 }, 10, out _));

        // 功能码不是 0x03
        Assert.False(Crc16Helper.TryPeekReadResponseLength(new byte[] { 0x01, 0x04, 0x0A }, 10, out _));

        // 从站地址不符
        Assert.False(Crc16Helper.TryPeekReadResponseLength(
            new byte[] { 0x02, 0x03, 0x0A }, 10, out _, expectedSlaveAddress: 0x01));

        // 数据字节数不够解析
        Assert.False(Crc16Helper.TryPeekReadResponseLength(new byte[] { 0x01, 0x03, 0x04 }, 10, out _));
    }

    [Fact]
    public void TryGetReadResponseFrameLength_StillRequiresCompleteFrame()
    {
        var full = BuildBdswlFrame(25.5, 60.25, 101.3);

        Assert.True(Crc16Helper.TryGetReadResponseFrameLength(full, 10, out int length, expectedSlaveAddress: 0x01));
        Assert.Equal(full.Length, length);

        // 截断的帧不能当成完整帧
        Assert.False(Crc16Helper.TryGetReadResponseFrameLength(full[..14], 10, out _));
    }

    // ── 帧构造 ─────────────────────────────────────────────────────────────

    private static byte[] BuildBdswlFrame(
        double tempC, double humiRh, double pressKpa, byte address = 0x01, byte dataBytes = 10)
    {
        int tempRaw = (int)Math.Round(tempC * 100) + 2000;
        int humiRaw = (int)Math.Round(humiRh * 100);
        int pressRaw = (int)Math.Round(pressKpa * 100);

        var payload = new List<byte> { address, 0x03, dataBytes };
        payload.Add((byte)(tempRaw >> 8)); payload.Add((byte)(tempRaw & 0xFF));
        payload.Add((byte)(humiRaw >> 8)); payload.Add((byte)(humiRaw & 0xFF));
        payload.Add(0x00); payload.Add(0x00);   // 第 3 个寄存器未用
        payload.Add(0x00); payload.Add(0x00);   // 第 4 个寄存器未用
        payload.Add((byte)(pressRaw >> 8)); payload.Add((byte)(pressRaw & 0xFF));

        // 设备多返回 2 个字节时（dataBytes=12），尾部补两个无用字节，CRC 仍覆盖整帧
        for (int i = 10; i < dataBytes; i++) payload.Add(0x00);

        return Crc16Helper.AppendModbusCrc(payload.ToArray());
    }

    private static byte[] BuildZwd415Frame(
        float voltage, float current, float power, float frequency, byte address = 0x02, float powerFactor = 0f)
    {
        var data = new List<byte>();
        data.AddRange(BigEndianFloat(voltage));     // 0x1000 电压
        data.AddRange(BigEndianFloat(current));     // 0x1002 电流
        data.AddRange(BigEndianFloat(power));       // 0x1004 有功功率
        data.AddRange(BigEndianFloat(powerFactor)); // 0x1006 功率因数
        data.AddRange(BigEndianFloat(frequency));   // 0x1008 频率

        var payload = new List<byte> { address, 0x03, (byte)data.Count };
        payload.AddRange(data);

        return Crc16Helper.AppendModbusCrc(payload.ToArray());
    }

    private static byte[] BigEndianFloat(float value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        return bytes;
    }

    /// <summary>
    /// 假串口通道：按队列依次吐出预设响应，并记录被调用次数（用于验证重试上限）。
    /// </summary>
    private sealed class FakeSerialChannel : ISerialChannel
    {
        private readonly Queue<byte[]?> _byteResponses = new();
        private readonly Queue<string?> _lineResponses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public int ByteSendCount { get; private set; }

        /// <summary>接口要求声明，这里实际会触发（模拟帧日志），避免 CS0067。</summary>
        public event Action<string>? RawFrameLogged;

        public FakeSerialChannel EnqueueBytes(params byte[]?[] responses)
        {
            foreach (var response in responses) _byteResponses.Enqueue(response);
            return this;
        }

        public FakeSerialChannel EnqueueLines(params string?[] responses)
        {
            foreach (var response in responses) _lineResponses.Enqueue(response);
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

        /// <summary>最近一次调用传入的帧长解析器，用于断言驱动确实启用了两段式读取。</summary>
        public Func<byte[], int, int>? LastFrameLengthResolver { get; private set; }

        /// <summary>最近一次发送的请求帧（用于断言驱动组帧的从站地址/功能码/寄存器）。</summary>
        public byte[]? LastRequest { get; private set; }

        public Task<byte[]?> SendAndReceiveBytesAsync(
            byte[] request, int expectedMinBytes, int initialDelayMs = 40, int timeoutMs = 600,
            CancellationToken ct = default, Func<byte[], int, int>? frameLengthResolver = null)
        {
            LastFrameLengthResolver = frameLengthResolver;
            LastRequest = request;
            ct.ThrowIfCancellationRequested();
            ByteSendCount++;
            RawFrameLogged?.Invoke($"TX[{PortName}]: {request.Length} bytes");

            var response = _byteResponses.Count > 0 ? _byteResponses.Dequeue() : null;
            if (response != null) RawFrameLogged?.Invoke($"RX[{PortName}]: {response.Length} bytes");
            return Task.FromResult(response);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_lineResponses.Count > 0 ? _lineResponses.Dequeue() : null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
