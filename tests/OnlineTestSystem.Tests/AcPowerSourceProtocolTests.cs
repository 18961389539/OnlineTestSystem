using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// PA63000 变频电源协议回归测试：对照说明书范例校验 8 字节帧、累加和校验、
/// 读写操作码与测量量换算，不依赖物理串口。
/// </summary>
public class AcPowerSourceProtocolTests
{
    // ── 帧构造（对照说明书举例，均为 16 进制）────────────────────────────

    [Theory]
    [InlineData(Pa63000AcPowerSource.OpAutoRangeVoltage, 1200u, "01 57 33 B0 04 00 00 3F")] // 自动档 120V
    [InlineData(Pa63000AcPowerSource.OpAutoRangeVoltage, 2400u, "01 57 33 60 09 00 00 F4")] // 自动档 240V
    [InlineData(Pa63000AcPowerSource.OpHighRangeVoltage, 1200u, "01 57 32 B0 04 00 00 3E")] // 高档 120V
    [InlineData(Pa63000AcPowerSource.OpHighRangeVoltage, 2400u, "01 57 32 60 09 00 00 F3")] // 高档 240V
    [InlineData(Pa63000AcPowerSource.OpTargetFrequency, 600u, "01 57 31 58 02 00 00 E3")]   // 频率 60Hz
    [InlineData(Pa63000AcPowerSource.OpOutputOn, 0u, "01 57 35 00 00 00 00 8D")]            // 输出 ON
    [InlineData(Pa63000AcPowerSource.OpOutputOff, 0u, "01 57 36 00 00 00 00 8E")]           // 输出 OFF
    [InlineData(Pa63000AcPowerSource.OpOutputStatus, 0x00000100u, "01 57 30 00 01 00 00 89")] // 清除故障
    public void Frame_MatchesManualExamples(byte opcode, uint data, string expectedHex)
    {
        var frame = Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandWrite, opcode, data);

        Assert.Equal(expectedHex, Crc16Helper.BytesToHex(frame));
    }

    [Fact]
    public void Checksum_IsLowByteOfFirstSevenBytesSum()
    {
        // 01+57+33+B0+04 = 0x13F → 0x3F
        Assert.Equal(0x3F, Pa63000AcPowerSource.Checksum(new byte[] { 0x01, 0x57, 0x33, 0xB0, 0x04, 0x00, 0x00 }));
        // 01+57+35 = 0x8D
        Assert.Equal(0x8D, Pa63000AcPowerSource.Checksum(new byte[] { 0x01, 0x57, 0x35, 0x00, 0x00, 0x00, 0x00 }));
    }

    // ── 响应解析 ───────────────────────────────────────────────────────

    [Fact]
    public void ParseResponse_ReadsLittleEndianDataAndValidatesAllFields()
    {
        // Vrms 原始值 0x0100 = 256 → 25.6V；校验码 01+52+61+00+01 = 0xB5
        var good = Crc16Helper.HexToBytes("01526100010000B5");

        Assert.True(Pa63000AcPowerSource.TryParseResponse(
            good, 0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, out uint data));
        Assert.Equal(0x0100u, data);

        // 校验码错
        var badChecksum = (byte[])good.Clone();
        badChecksum[7] ^= 0xFF;
        Assert.False(Pa63000AcPowerSource.TryParseResponse(
            badChecksum, 0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, out _));

        // 设备号 / 命令码 / 操作码不符
        Assert.False(Pa63000AcPowerSource.TryParseResponse(
            good, 0x02, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, out _));
        Assert.False(Pa63000AcPowerSource.TryParseResponse(
            good, 0x01, Pa63000AcPowerSource.CommandWrite, Pa63000AcPowerSource.OpVrms, out _));
        Assert.False(Pa63000AcPowerSource.TryParseResponse(
            good, 0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpIrms, out _));

        // 截断 / 空
        Assert.False(Pa63000AcPowerSource.TryParseResponse(good[..7], 0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, out _));
        Assert.False(Pa63000AcPowerSource.TryParseResponse(null, 0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, out _));
    }

    // ── 读测量值 ───────────────────────────────────────────────────────

    [Fact]
    public async Task ReadAsync_ReadsStatusAndAllMeasurementsInDocumentedUnits()
    {
        var channel = new FakeChannel()
            // 0x30 状态：字节2=1 高档、字节3=1 输出 → 0x01010000
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x01010000))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, 2200))   // 220.0V
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpIrms, 1250))   // 1.250A
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVpeak, 3111))  // 311.1V
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpIpeak, 1768))  // 1.768A
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpPva, 2750))    // 275.0VA
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpPw, 2695))     // 269.5W
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpPf, 980))     // 0.980
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 500));  // 50.0Hz

        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        var reading = await source.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(220.0, reading.Value.VoltageRms, 1);
        Assert.Equal(1.250, reading.Value.CurrentRms, 3);
        Assert.Equal(311.1, reading.Value.VoltagePeak, 1);
        Assert.Equal(1.768, reading.Value.CurrentPeak, 3);
        Assert.Equal(275.0, reading.Value.ApparentPower, 1);
        Assert.Equal(269.5, reading.Value.ActivePower, 1);
        Assert.Equal(0.980, reading.Value.PowerFactor, 3);
        Assert.Equal(50.0, reading.Value.Frequency, 1);
        Assert.True(reading.Value.IsOutputOn);
        Assert.True(reading.Value.IsHighRange);
        Assert.False(reading.Value.IsPowerFault);
        Assert.False(reading.Value.IsCurrentOverload);

        Assert.Equal(9, channel.Requests.Count);
        byte[] expectedOpcodes =
        {
            Pa63000AcPowerSource.OpOutputStatus,
            Pa63000AcPowerSource.OpVrms,
            Pa63000AcPowerSource.OpIrms,
            Pa63000AcPowerSource.OpVpeak,
            Pa63000AcPowerSource.OpIpeak,
            Pa63000AcPowerSource.OpPva,
            Pa63000AcPowerSource.OpPw,
            Pa63000AcPowerSource.OpPf,
            Pa63000AcPowerSource.OpFreq
        };
        for (int i = 0; i < expectedOpcodes.Length; i++)
        {
            Assert.Equal(0x01, channel.Requests[i][0]);
            Assert.Equal(Pa63000AcPowerSource.CommandRead, channel.Requests[i][1]);
            Assert.Equal(expectedOpcodes[i], channel.Requests[i][2]);
        }
    }

    [Fact]
    public async Task ReadAsync_DecodesOverloadAndFaultFlags()
    {
        // 字节0=1 电流过载、字节1=1 电源故障、字节2=0 低档、字节3=0 未输出
        var channel = new FakeChannel()
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x00000101))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVrms, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpIrms, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpVpeak, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpIpeak, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpPva, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpPw, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpPf, 0))
            .Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 0));

        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        var reading = await source.ReadAsync();

        Assert.NotNull(reading);
        Assert.False(reading.Value.IsOutputOn);
        Assert.False(reading.Value.IsHighRange);
        Assert.True(reading.Value.IsCurrentOverload);
        Assert.True(reading.Value.IsPowerFault);
    }

    [Fact]
    public async Task ReadAsync_RetriesOnceAfterEmptyResponse()
    {
        byte[] readOpcodes =
        {
            Pa63000AcPowerSource.OpOutputStatus,
            Pa63000AcPowerSource.OpVrms,
            Pa63000AcPowerSource.OpIrms,
            Pa63000AcPowerSource.OpVpeak,
            Pa63000AcPowerSource.OpIpeak,
            Pa63000AcPowerSource.OpPva,
            Pa63000AcPowerSource.OpPw,
            Pa63000AcPowerSource.OpPf,
            Pa63000AcPowerSource.OpFreq
        };

        var channel = new FakeChannel().Enqueue((byte[]?)null); // 第一次状态读取无应答
        foreach (byte opcode in readOpcodes)
        {
            uint value = opcode == Pa63000AcPowerSource.OpFreq ? 500u : 0u;
            channel.Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, opcode, value));
        }

        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        var reading = await source.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(50.0, reading.Value.Frequency, 1);
        Assert.Equal(10, channel.Requests.Count); // 1 次失败 + 重试 9 条
    }

    // ── 写操作（手册范例逐字节校验）────────────────────────────────────

    [Fact]
    public async Task WriteCommands_SendManualFramesAndAcceptEcho()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        Assert.True(await source.SetVoltageAsync(120.0));
        Assert.True(await source.SetHighRangeVoltageAsync(240.0));
        Assert.True(await source.SetFrequencyAsync(60.0));
        Assert.True(await source.SetOutputAsync(true));
        Assert.True(await source.SetOutputAsync(false));
        Assert.True(await source.ClearFaultAsync());

        Assert.Equal("01 57 33 B0 04 00 00 3F", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 57 32 60 09 00 00 F3", Crc16Helper.BytesToHex(channel.Requests[1]));
        Assert.Equal("01 57 31 58 02 00 00 E3", Crc16Helper.BytesToHex(channel.Requests[2]));
        Assert.Equal("01 57 35 00 00 00 00 8D", Crc16Helper.BytesToHex(channel.Requests[3]));
        Assert.Equal("01 57 36 00 00 00 00 8E", Crc16Helper.BytesToHex(channel.Requests[4]));
        Assert.Equal("01 57 30 00 01 00 00 89", Crc16Helper.BytesToHex(channel.Requests[5]));
    }

    [Fact]
    public async Task SetMaxCurrent_UsesMilliampScaleAndRejectsOutOfRange()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        Assert.True(await source.SetMaxCurrentAsync(30.0));
        Assert.Equal("01 57 34 30 75 00 00 31", Crc16Helper.BytesToHex(channel.Requests[0]));

        // 超出 0~30A 不发送任何帧
        Assert.False(await source.SetMaxCurrentAsync(30.001));
        Assert.False(await source.SetFrequencyAsync(44.9));
        Assert.False(await source.SetFrequencyAsync(120.1));
        Assert.False(await source.SetVoltageAsync(300.1));
        Assert.False(await source.SetVoltageAsync(-1));
        Assert.Single(channel.Requests);
    }

    [Fact]
    public async Task Write_RejectsMismatchedEcho()
    {
        // 响应操作码与请求不一致：不能当成成功
        var channel = new FakeChannel().Enqueue(Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandWrite, Pa63000AcPowerSource.OpAutoRangeVoltage, 1200));

        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        Assert.False(await source.SetOutputAsync(true));
    }

    [Fact]
    public async Task OutputOn_AcceptsManualSuccessResponseReturningStateOne()
    {
        // 手册范例：输出 ON 请求数据 0，成功响应回传输出状态 1（不是逐字节回显）
        var channel = new FakeChannel().Enqueue(Convert.FromHexString("015735010000008E"));
        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM3");

        Assert.True(await source.SetOutputAsync(true));
    }

    [Fact]
    public async Task ReadSerialNumber_ReturnsFourByteValue()
    {
        var channel = new FakeChannel().Enqueue(
            Pa63000AcPowerSource.BuildFrame(0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpSerialNumber, 63001));

        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        Assert.Equal(63001u, await source.ReadSerialNumberAsync());
    }

    [Fact]
    public async Task SoftwareReset_SendsXCommandWithoutWaitingForResponse()
    {
        var channel = new FakeChannel();

        await using var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM6");

        Assert.True(await source.SoftwareResetAsync());
        Assert.Equal("01 58 00 00 00 00 00 59", Crc16Helper.BytesToHex(channel.Requests[0]));
    }

    [Fact]
    public async Task DeviceId_IsUsedInFrames()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var source = new Pa63000AcPowerSource(channel) { DeviceId = 0x05 };
        await source.ConnectAsync("COM6");

        Assert.True(await source.SetOutputAsync(true));
        Assert.Equal(0x05, channel.Requests[0][0]);
        Assert.Equal(Pa63000AcPowerSource.Checksum(channel.Requests[0].AsSpan(0, 7)), channel.Requests[0][7]);
    }

    private sealed class FakeChannel : ISerialChannel
    {
        private readonly Queue<byte[]?> _responses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public bool EchoWrites { get; set; }
        public List<byte[]> Requests { get; } = new();

        public event Action<string>? RawFrameLogged { add { } remove { } }

        public FakeChannel Enqueue(params byte[]?[] responses)
        {
            foreach (var response in responses) _responses.Enqueue(response);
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

            if (EchoWrites && request.Length >= 2 && request[1] == Pa63000AcPowerSource.CommandWrite)
                return Task.FromResult<byte[]?>((byte[])request.Clone());

            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : null);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
