using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 数控型直流电源协议回归测试：对照说明书范例校验 Modbus RTU 帧构造/解析
/// 与 SCPI 指令/应答解析，不依赖物理串口。
/// </summary>
public class PowerSupplyProtocolTests
{
    // ── Modbus RTU 帧构造（对照说明书范例）─────────────────────────────

    [Fact]
    public void Rtu_ReadRequest_MatchesManualExample()
    {
        // 手册：查询实际输出电压/电流 → 01 04 03 e8 00 02 f1 bb
        var frame = DcPowerSupply.BuildReadRequest(0x01, DcPowerSupply.RegOutputVoltage, 2);

        Assert.Equal("01 04 03 E8 00 02 F1 BB", Crc16Helper.BytesToHex(frame));
    }

    [Fact]
    public void Rtu_WriteSetpointsRequest_MatchesManualExample2()
    {
        // 手册范例 2：设置 38V（3800=0x0ED8）、25.6A（256=0x0100）
        var frame = DcPowerSupply.BuildWriteRegistersRequest(0x01, DcPowerSupply.RegSetVoltage, 0x0ED8, 0x0100);

        Assert.Equal("01 10 07 D1 00 02 04 0E D8 01 00 9A 4C", Crc16Helper.BytesToHex(frame));
    }

    [Fact]
    public void Rtu_OutputOnRequest_MatchesManualExample()
    {
        // 手册：启动输出 → 01 10 07 e0 00 01 02 ff ff c7 40
        var frame = DcPowerSupply.BuildWriteRegistersRequest(0x01, DcPowerSupply.RegOutputControl, 0xFFFF);

        Assert.Equal("01 10 07 E0 00 01 02 FF FF C7 40", Crc16Helper.BytesToHex(frame));
    }

    // ── Modbus RTU 解析 ────────────────────────────────────────────────

    [Fact]
    public void Rtu_ParseManualReadResponse()
    {
        // 手册应答：01 04 04 0e d8 01 00 78 c7 → 电压 3800、电流 256
        var resp = Crc16Helper.HexToBytes("0104040ED8010078C7");

        Assert.True(DcPowerSupply.TryParseReadResponse(resp, 0x01, 2, out var registers));
        Assert.Equal(new ushort[] { 0x0ED8, 0x0100 }, registers);

        // 50V300A 规格：电压 2 位小数、电流 1 位小数
        Assert.Equal(38.0, DcPowerSupply.RawToValue(registers[0], 2), 3);
        Assert.Equal(25.6, DcPowerSupply.RawToValue(registers[1], 1), 3);
    }

    [Fact]
    public void Rtu_ParseRejectsBadCrcWrongSlaveAndTruncated()
    {
        var good = Crc16Helper.HexToBytes("0104040ED8010078C7");

        Assert.True(DcPowerSupply.TryParseReadResponse(good, 0x01, 2, out _));

        var badCrc = (byte[])good.Clone();
        badCrc[^1] ^= 0xFF;
        Assert.False(DcPowerSupply.TryParseReadResponse(badCrc, 0x01, 2, out _));

        Assert.False(DcPowerSupply.TryParseReadResponse(good, 0x02, 2, out _));
        Assert.False(DcPowerSupply.TryParseReadResponse(good[..8], 0x01, 2, out _));
        Assert.False(DcPowerSupply.TryParseReadResponse(null, 0x01, 2, out _));
    }

    [Fact]
    public void Rtu_DecodeStatusBits()
    {
        // 位 0=输出、位 1=恒流、位 2=恒压、位 4=过温、位 5=过流、位 6=过压、位 15=故障
        var outputOn = DcPowerSupply.DecodeRtuStatus(0x0001, 38.0, 25.6);
        Assert.True(outputOn.IsOutputOn);
        Assert.False(outputOn.IsConstantCurrent);
        Assert.False(outputOn.IsConstantVoltage);
        Assert.False(outputOn.IsFault);

        var cc = DcPowerSupply.DecodeRtuStatus(0x0003, 10.0, 5.0);
        Assert.True(cc.IsOutputOn);
        Assert.True(cc.IsConstantCurrent);

        var cv = DcPowerSupply.DecodeRtuStatus(0x0005, 38.0, 25.6);
        Assert.True(cv.IsOutputOn);
        Assert.True(cv.IsConstantVoltage);

        var protections = DcPowerSupply.DecodeRtuStatus(0x8070, 0, 0);
        Assert.True(protections.IsOverTemperature);
        Assert.True(protections.IsOverCurrent);
        Assert.True(protections.IsOverVoltage);
        Assert.True(protections.IsFault);
    }

    [Fact]
    public void Rtu_FixedPointConversion_RoundTripsAndRejectsInvalid()
    {
        Assert.True(DcPowerSupply.TryValueToRaw(38.0, 2, out ushort vRaw));
        Assert.Equal(3800, vRaw);
        Assert.Equal(38.0, DcPowerSupply.RawToValue(vRaw, 2), 3);

        Assert.True(DcPowerSupply.TryValueToRaw(25.6, 1, out ushort cRaw));
        Assert.Equal(256, cRaw);

        // 1000V10A 规格：电压 1 位、电流 3 位
        Assert.True(DcPowerSupply.TryValueToRaw(50.0, 1, out ushort v50));
        Assert.Equal(500, v50);
        Assert.True(DcPowerSupply.TryValueToRaw(3.0, 3, out ushort i3));
        Assert.Equal(3000, i3);

        Assert.False(DcPowerSupply.TryValueToRaw(-1, 2, out _));
        Assert.False(DcPowerSupply.TryValueToRaw(double.NaN, 2, out _));
        Assert.False(DcPowerSupply.TryValueToRaw(9999, 2, out _)); // 超出 16 位寄存器范围
    }

    [Fact]
    public async Task Rtu_ReadAsync_SendsFc04RequestsAndDecodesStatus()
    {
        var channel = new FakeChannel()
            // 1000 起 2 个输入寄存器：38.00V / 25.6A
            .EnqueueBytes(Crc16Helper.HexToBytes("0104040ED8010078C7"))
            // 1007 状态：位 0 输出开 + 位 2 恒压
            .EnqueueBytes(Crc16Helper.HexToBytes("01040200057933"));

        await using var psu = new DcPowerSupply(channel) { VoltageDecimals = 2, CurrentDecimals = 1 };
        await psu.ConnectAsync("COM5");

        var reading = await psu.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(38.0, reading.Value.OutputVoltage, 2);
        Assert.Equal(25.6, reading.Value.OutputCurrent, 2);
        Assert.True(reading.Value.IsOutputOn);
        Assert.True(reading.Value.IsConstantVoltage);
        Assert.False(reading.Value.IsConstantCurrent);

        Assert.Equal(2, channel.ByteRequests.Count);
        Assert.Equal("01 04 03 E8 00 02 F1 BB", Crc16Helper.BytesToHex(channel.ByteRequests[0]));
        Assert.Equal("01 04 03 EF 00 01 00 7B", Crc16Helper.BytesToHex(channel.ByteRequests[1]));
    }

    [Fact]
    public void Rtu_FrameLengthResolver_AcceptsFc04OnlyForMatchingSlave()
    {
        // 4 个数据字节 → 3 + 4 + 2 = 9
        Assert.Equal(9, DcPowerSupply.PeekReadResponseLength(new byte[] { 0x01, 0x04, 0x04 }, 3, 0x01, 2));
        // 2 个数据字节 → 7
        Assert.Equal(7, DcPowerSupply.PeekReadResponseLength(new byte[] { 0x01, 0x04, 0x02 }, 3, 0x01, 1));
        // 从站不符 / 功能码不符（含异常响应 0x84）→ 0
        Assert.Equal(0, DcPowerSupply.PeekReadResponseLength(new byte[] { 0x02, 0x04, 0x04 }, 3, 0x01, 2));
        Assert.Equal(0, DcPowerSupply.PeekReadResponseLength(new byte[] { 0x01, 0x84, 0x02 }, 3, 0x01, 2));
        // 数据字节数不足以解析 → 0
        Assert.Equal(0, DcPowerSupply.PeekReadResponseLength(new byte[] { 0x01, 0x04, 0x02 }, 3, 0x01, 2));
    }

    [Fact]
    public async Task Rtu_ApplyAndSetOutput_MatchManualFramesAndAcceptEcho()
    {
        var channel = new FakeChannel()
            .EnqueueBytes(Crc16Helper.HexToBytes("011007D100021085")) // 写 2001/2002 的应答
            .EnqueueBytes(Crc16Helper.HexToBytes("011007E00001014B")); // 写 2016 的应答

        await using var psu = new DcPowerSupply(channel) { VoltageDecimals = 2, CurrentDecimals = 1 };
        await psu.ConnectAsync("COM5");

        Assert.True(await psu.ApplyAsync(38.0, 25.6));
        Assert.True(await psu.SetOutputAsync(true));

        Assert.Equal("01 10 07 D1 00 02 04 0E D8 01 00 9A 4C", Crc16Helper.BytesToHex(channel.ByteRequests[0]));
        Assert.Equal("01 10 07 E0 00 01 02 FF FF C7 40", Crc16Helper.BytesToHex(channel.ByteRequests[1]));
    }

    [Fact]
    public async Task Rtu_WriteRejectsMismatchedEcho()
    {
        // 写 2016 却回了 2001/2002 的应答：不能当成成功
        var channel = new FakeChannel().EnqueueBytes(Crc16Helper.HexToBytes("011007D100021085"));

        await using var psu = new DcPowerSupply(channel);
        await psu.ConnectAsync("COM5");

        Assert.False(await psu.SetOutputAsync(true));
    }

    [Fact]
    public async Task Rtu_SetProtection_WritesTwoNonAdjacentRegisters()
    {
        var channel = new FakeChannel()
            .EnqueueBytes(Crc16Helper.HexToBytes("011007D30001F144")) // 2003 过压
            .EnqueueBytes(Crc16Helper.HexToBytes("011007D500011145")); // 2005 过流

        await using var psu = new DcPowerSupply(channel) { VoltageDecimals = 2, CurrentDecimals = 1 };
        await psu.ConnectAsync("COM5");

        Assert.True(await psu.SetProtectionAsync(40.0, 30.0));
        Assert.Equal(2, channel.ByteRequests.Count);
        // 2003 写 4000=0x0FA0；2005 写 300=0x012C
        Assert.Equal("01 10 07 D3 00 01 02 0F A0", Crc16Helper.BytesToHex(channel.ByteRequests[0][..9]));
        Assert.Equal("01 10 07 D5 00 01 02 01 2C", Crc16Helper.BytesToHex(channel.ByteRequests[1][..9]));
    }

    // ── SCPI ───────────────────────────────────────────────────────────

    [Fact]
    public void Scpi_ParseHelpers()
    {
        Assert.True(DcPowerSupply.TryParseScpiNumber("38.000", out double v));
        Assert.Equal(38.0, v, 3);
        Assert.True(DcPowerSupply.TryParseScpiNumber("25.6A\r\n", out double c));
        Assert.Equal(25.6, c, 3);
        Assert.False(DcPowerSupply.TryParseScpiNumber("NaN", out _));
        Assert.False(DcPowerSupply.TryParseScpiNumber("CV", out _));
        Assert.False(DcPowerSupply.TryParseScpiNumber(null, out _));

        Assert.True(DcPowerSupply.TryParseScpiBool("1", out bool on));
        Assert.True(on);
        Assert.True(DcPowerSupply.TryParseScpiBool("ON\r\n", out on));
        Assert.True(on);
        Assert.True(DcPowerSupply.TryParseScpiBool("0", out on));
        Assert.False(on);
        Assert.True(DcPowerSupply.TryParseScpiBool("OFF", out on));
        Assert.False(on);
        Assert.False(DcPowerSupply.TryParseScpiBool("MAYBE", out _));

        Assert.True(DcPowerSupply.TryParseScpiPair("38.000,25.600", out double pv, out double pc));
        Assert.Equal(38.0, pv, 3);
        Assert.Equal(25.6, pc, 3);
        Assert.False(DcPowerSupply.TryParseScpiPair("38.000", out _, out _));
    }

    [Fact]
    public async Task Scpi_ReadAsync_ParsesVoltageCurrentAndState()
    {
        var channel = new FakeChannel().EnqueueLines("38.000", "25.600", "1", "CV");

        await using var psu = new DcPowerSupply(channel) { Protocol = PowerSupplyProtocol.Scpi };
        await psu.ConnectAsync("COM5");

        var reading = await psu.ReadAsync();

        Assert.NotNull(reading);
        Assert.Equal(38.0, reading.Value.OutputVoltage, 2);
        Assert.Equal(25.6, reading.Value.OutputCurrent, 2);
        Assert.True(reading.Value.IsOutputOn);
        Assert.True(reading.Value.IsConstantVoltage);
        Assert.False(reading.Value.IsConstantCurrent);
        Assert.Equal(
            new[] { "MEAS:VOLT?", "MEAS:CURR?", "OUTP?", "MEAS:OUTP:COND?" },
            channel.LineCommands);
    }

    [Fact]
    public async Task Scpi_SetOutput_SendsOnAndVerifiesQuery()
    {
        var channel = new FakeChannel().EnqueueLines(null, "1");

        await using var psu = new DcPowerSupply(channel) { Protocol = PowerSupplyProtocol.Scpi };
        await psu.ConnectAsync("COM5");

        Assert.True(await psu.SetOutputAsync(true));
        Assert.Equal(new[] { "OUTP ON", "OUTP?" }, channel.LineCommands);
    }

    [Fact]
    public async Task Scpi_SetVoltage_VerifiesByQueryAndRejectsMismatch()
    {
        var channel = new FakeChannel()
            .EnqueueLines(null, "12.500")
            .EnqueueLines(null, "13.000");

        await using var psu = new DcPowerSupply(channel) { Protocol = PowerSupplyProtocol.Scpi };
        await psu.ConnectAsync("COM5");

        Assert.True(await psu.SetVoltageAsync(12.5));
        Assert.False(await psu.SetVoltageAsync(12.5));
        Assert.Equal(new[] { "VOLT 12.5", "VOLT?", "VOLT 12.5", "VOLT?" }, channel.LineCommands);
    }

    [Fact]
    public async Task Scpi_Apply_SendsApplyAndVerifiesPair()
    {
        var channel = new FakeChannel().EnqueueLines(null, "38.000,25.600");

        await using var psu = new DcPowerSupply(channel) { Protocol = PowerSupplyProtocol.Scpi };
        await psu.ConnectAsync("COM5");

        Assert.True(await psu.ApplyAsync(38.0, 25.6));
        Assert.Equal(new[] { "APPL 38,25.6", "APPL?" }, channel.LineCommands);
    }

    [Fact]
    public async Task Scpi_RetriesOnceAfterEmptyResponse()
    {
        var channel = new FakeChannel()
            .EnqueueLines((string?)null)             // 第一次 MEAS:VOLT? 无应答
            .EnqueueLines("38.000", "25.600", "1", "CC");

        await using var psu = new DcPowerSupply(channel) { Protocol = PowerSupplyProtocol.Scpi };
        await psu.ConnectAsync("COM5");

        var reading = await psu.ReadAsync();

        Assert.NotNull(reading);
        Assert.True(reading.Value.IsConstantCurrent);
        Assert.Equal(5, channel.LineCommands.Count); // 1 次失败 + 重试 4 条查询
    }

    private sealed class FakeChannel : ISerialChannel
    {
        private readonly Queue<byte[]?> _byteResponses = new();
        private readonly Queue<string?> _lineResponses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public List<byte[]> ByteRequests { get; } = new();
        public List<string> LineCommands { get; } = new();

        public event Action<string>? RawFrameLogged { add { } remove { } }

        public FakeChannel EnqueueBytes(params byte[]?[] responses)
        {
            foreach (var response in responses) _byteResponses.Enqueue(response);
            return this;
        }

        public FakeChannel EnqueueLines(params string?[] responses)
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

        public Task<byte[]?> SendAndReceiveBytesAsync(
            byte[] request, int expectedMinBytes, int initialDelayMs = 40, int timeoutMs = 600,
            CancellationToken ct = default, Func<byte[], int, int>? frameLengthResolver = null)
        {
            ct.ThrowIfCancellationRequested();
            ByteRequests.Add(request);
            return Task.FromResult(_byteResponses.Count > 0 ? _byteResponses.Dequeue() : null);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            LineCommands.Add(command);
            return Task.FromResult(_lineResponses.Count > 0 ? _lineResponses.Dequeue() : null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
