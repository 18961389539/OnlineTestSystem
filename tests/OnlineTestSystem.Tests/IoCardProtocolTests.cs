using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Mock;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// HHC-R4I4D IO 模块协议回归测试：对照《数字量输入输出系列使用手册（RS485/RS232 版）V3.0》
/// 校验帧构造、CRC、位/寄存器响应解析与全部读写操作码，不依赖物理串口。
/// </summary>
public class IoCardProtocolTests
{
    // ── 帧构造（对照手册范例）──────────────────────────────────────────

    [Fact]
    public void Frame_WriteSingleCoil_MatchesManualExamples()
    {
        // 手册：控制通道 1 打开 / 关闭
        Assert.Equal("01 05 00 00 FF 00 8C 3A",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0000, true)));
        Assert.Equal("01 05 00 00 00 00 CD CA",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0000, false)));
    }

    [Fact]
    public void Frame_WriteMultipleCoils_MatchesManualExample()
    {
        // 手册：控制第一通道至第四通道继电器吸合 → 01 0F 00 00 00 04 01 0F 7E 92
        var frame = HhcR4I4DController.BuildWriteMultipleCoilsRequest(
            0x01, 0x0000, 4, new byte[] { 0x0F });

        Assert.Equal("01 0F 00 00 00 04 01 0F 7E 92", Crc16Helper.BytesToHex(frame));
    }

    [Fact]
    public void Frame_WriteSingleRegister_MatchesManualExamples()
    {
        // 设置第一通道为联动模式：01 06 00 96 00 01 A8 26
        Assert.Equal("01 06 00 96 00 01 A8 26",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0096, 1)));
        // 通讯断开 10 秒后所有输出关闭：01 06 00 30 00 64 88 2E
        Assert.Equal("01 06 00 30 00 64 88 2E",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0030, 100)));
        // 主动上传：任一输入口变化上传 / 每 1 秒上传一次
        Assert.Equal("01 06 00 31 00 01 19 C5",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0031, 1)));
        Assert.Equal("01 06 00 31 00 64 D9 EE",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0031, 100)));
        // 修改站号为 2 / 波特率为 19200
        Assert.Equal("01 06 00 32 00 02 A9 C4",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0032, 2)));
        Assert.Equal("01 06 00 33 00 03 39 C4",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0033, 3)));
        // 按位控制通道 1~16（0x05 = 通道 1、3 开）
        Assert.Equal("01 06 00 35 00 05 59 C7",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0035, 5)));
    }

    [Fact]
    public void Frame_ReadRequests_MatchManualExamples()
    {
        // 手册：读通道 1 离散输入 → 01 02 00 00 00 01 B9 CA
        Assert.Equal("01 02 00 00 00 01 B9 CA",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildReadDiscreteInputsRequest(0x01, 0x0000, 1)));
        // 手册：读第一通道输入寄存器 → 01 04 00 00 00 01 31 CA
        Assert.Equal("01 04 00 00 00 01 31 CA",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildReadRegistersRequest(0x01, 0x04, 0x0000, 1)));
        // 读通道 1 工作模式（保持寄存器 0x0096）
        Assert.Equal("01 03 00 96 00 01 64 26",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildReadRegistersRequest(0x01, 0x03, 0x0096, 1)));
        // 读 0x0000 起 4 路线圈
        Assert.Equal("01 01 00 00 00 04 3D C9",
            Crc16Helper.BytesToHex(HhcR4I4DController.BuildReadCoilsRequest(0x01, 0x0000, 4)));
    }

    // ── 响应解析 ───────────────────────────────────────────────────────

    [Fact]
    public void ParseBitsResponse_ReadsCoilsAndDiscreteInputs()
    {
        // 手册 FC01 应答（四路全 0）：01 01 01 00 51 88
        Assert.True(HhcR4I4DController.TryParseBitsResponse(
            Crc16Helper.HexToBytes("010101005188"), 0x01, 0x01, 4, out int mask));
        Assert.Equal(0, mask);

        // 通道 1、3 闭合：01 01 01 05 91 8B
        Assert.True(HhcR4I4DController.TryParseBitsResponse(
            Crc16Helper.HexToBytes("01010105918B"), 0x01, 0x01, 4, out mask));
        Assert.Equal(0x05, mask);

        // 手册 FC02 应答：未触发 01 02 01 00 A1 88；X1、X3 触发 01 02 01 05 61 8B
        Assert.True(HhcR4I4DController.TryParseBitsResponse(
            Crc16Helper.HexToBytes("01020100A188"), 0x01, 0x02, 4, out mask));
        Assert.Equal(0, mask);
        Assert.True(HhcR4I4DController.TryParseBitsResponse(
            Crc16Helper.HexToBytes("01020105618B"), 0x01, 0x02, 4, out mask));
        Assert.Equal(0x05, mask);

        // 8 出卡：bit4 对应 Y5：01 01 01 10 50 44 → mask = 0x10
        Assert.True(HhcR4I4DController.TryParseBitsResponse(
            Crc16Helper.HexToBytes("010101105044"), 0x01, 0x01, 8, out mask));
        Assert.Equal(0x10, mask);
    }

    [Fact]
    public void ParseBitsResponse_RejectsBadCrcWrongSlaveWrongFunctionAndTruncated()
    {
        var good = Crc16Helper.HexToBytes("01010105918B");

        Assert.False(HhcR4I4DController.TryParseBitsResponse(good, 0x02, 0x01, 4, out _));
        Assert.False(HhcR4I4DController.TryParseBitsResponse(good, 0x01, 0x02, 4, out _));

        var badCrc = (byte[])good.Clone();
        badCrc[^1] ^= 0xFF;
        Assert.False(HhcR4I4DController.TryParseBitsResponse(badCrc, 0x01, 0x01, 4, out _));

        Assert.False(HhcR4I4DController.TryParseBitsResponse(good[..5], 0x01, 0x01, 4, out _));
        Assert.False(HhcR4I4DController.TryParseBitsResponse(ReadOnlySpan<byte>.Empty, 0x01, 0x01, 4, out _));
    }

    [Fact]
    public void ParseRegistersResponse_ReadsManualExamples()
    {
        // 手册 FC04 已触发应答：01 04 02 00 01 78 F0
        Assert.True(HhcR4I4DController.TryParseRegistersResponse(
            Crc16Helper.HexToBytes("010402000178F0"), 0x01, 0x04, 1, out var regs));
        Assert.Equal(new ushort[] { 1 }, regs);

        // 通道 1 工作模式应答：01 03 02 00 01 79 84
        Assert.True(HhcR4I4DController.TryParseRegistersResponse(
            Crc16Helper.HexToBytes("01030200017984"), 0x01, 0x03, 1, out regs));
        Assert.Equal(new ushort[] { 1 }, regs);

        var bad = Crc16Helper.HexToBytes("010402000178F0");
        bad[^2] ^= 0xFF;
        Assert.False(HhcR4I4DController.TryParseRegistersResponse(bad, 0x01, 0x04, 1, out _));
        Assert.False(HhcR4I4DController.TryParseRegistersResponse(
            Crc16Helper.HexToBytes("010402000178F0"), 0x01, 0x03, 1, out _));
        Assert.False(HhcR4I4DController.TryParseRegistersResponse(
            Crc16Helper.HexToBytes("010402000178F0")[..6], 0x01, 0x04, 1, out _));
    }

    // ── 输出控制 ───────────────────────────────────────────────────────

    [Fact]
    public async Task SetChannelAsync_UsesManualBaseAddress0x0000AndAcceptsEcho()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelAsync(1, true));
        Assert.True(await io.SetChannelAsync(1, false));
        Assert.True(await io.SetChannelAsync(8, true));
        Assert.True(await io.SetChannelAsync(9, true));

        Assert.Equal("01 05 00 00 FF 00 8C 3A", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 05 00 00 00 00 CD CA", Crc16Helper.BytesToHex(channel.Requests[1]));
        // Y8 对应线圈 0x0007
        Assert.Equal("01 05 00 07 FF 00 3D FB", Crc16Helper.BytesToHex(channel.Requests[2]));
        // Y9 对应线圈 0x0008（四缸机型的效率2气缸）
        Assert.Equal("01 05 00 08 FF 00 0D F8", Crc16Helper.BytesToHex(channel.Requests[3]));
    }

    [Fact]
    public async Task SetChannelAsync_RejectsMismatchedEcho()
    {
        var channel = new FakeChannel().Enqueue(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0000, true));
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.False(await io.SetChannelAsync(1, false));
    }

    [Fact]
    public async Task SetChannelAsync_RetriesOnceAfterMissingResponse()
    {
        var frame = HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0002, false);
        var channel = new FakeChannel().Enqueue(null, frame);
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelAsync(3, false));
        Assert.Equal(2, channel.Requests.Count);
    }

    [Fact]
    public async Task SetChannelModeAsync_RetriesOnceAfterMissingResponse()
    {
        var frame = HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x00A5, 0);
        var channel = new FakeChannel().Enqueue(null, frame);
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelModeAsync(16, IoChannelMode.Normal));
        Assert.Equal(2, channel.Requests.Count);
    }

    [Fact]
    public async Task SetChannelAsync_RejectsOutOfRangeChannel()
    {
        await using var io = new HhcR4I4DController(new FakeChannel());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => io.SetChannelAsync(0, true));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => io.SetChannelAsync(17, true));
    }

    [Fact]
    public async Task SetAllAsync_SendsManualFc15FrameAndConfirmsByReadingCoils()
    {
        var channel = new FakeChannel()
            // FC0F 写 16 线圈应答：01 0F 00 00 00 10
            .Enqueue(Crc16Helper.HexToBytes("010F000000105407"))
            // FC01 回读：十六路全开 01 01 02 FF FF
            .Enqueue(Crc16Helper.HexToBytes("010102FFFFB84C"))
            // 再测全关：FC0F 应答 + FC01 回读全关 01 01 02 00 00
            .Enqueue(Crc16Helper.HexToBytes("010F000000105407"))
            .Enqueue(Crc16Helper.HexToBytes("0101020000B9FC"));

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetAllAsync(true));
        Assert.True(await io.SetAllOffAsync());

        Assert.Equal("01 0F 00 00 00 10 02 FF FF E3 90", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 01 00 00 00 10 3D C6", Crc16Helper.BytesToHex(channel.Requests[1]));
        Assert.Equal("01 0F 00 00 00 10 02 00 00 E2 20", Crc16Helper.BytesToHex(channel.Requests[2]));
    }

    [Fact]
    public async Task SetAllAsync_FailsWhenReadbackShowsRelayStillClosed()
    {
        var channel = new FakeChannel()
            .Enqueue(Crc16Helper.HexToBytes("010F000000105407"))
            // 回读仍有 Y1 闭合：01 01 02 01 00
            .Enqueue(Crc16Helper.HexToBytes("0101020100B86C"));

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.False(await io.SetAllOffAsync());
    }

    [Fact]
    public async Task ReadOutputsAndInputsAsync_ReturnSixteenOutputsAndEightInputs()
    {
        var channel = new FakeChannel()
            .Enqueue(Crc16Helper.HexToBytes("0101020500BAAC")) // 输出 Y1、Y3 开（低字节 0x05）
            .Enqueue(Crc16Helper.HexToBytes("0102010A218F")); // 输入 X2、X4 触发（0x0A）

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        var outputs = await io.ReadOutputsAsync();
        var inputs = await io.ReadInputsAsync();

        Assert.Equal(16, outputs!.Length);
        Assert.Equal(new[] { true, false, true }, outputs.Take(3));
        Assert.All(outputs.Skip(3), x => Assert.False(x));
        Assert.Equal(new[] { false, true, false, true, false, false, false, false }, inputs);
        Assert.Equal("01 01 00 00 00 10 3D C6", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 02 00 00 00 08 79 CC", Crc16Helper.BytesToHex(channel.Requests[1]));
    }

    [Fact]
    public async Task SetBitmaskAsync_UsesHoldingRegister0x0035()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetBitmaskAsync(0x05));
        Assert.True(await io.SetBitmaskAsync(0xFF));
        Assert.True(await io.SetBitmaskAsync(0x0100)); // 高位：Y9 可独立置位
        Assert.Equal("01 06 00 35 00 05 59 C7", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 06 00 35 00 FF D9 84", Crc16Helper.BytesToHex(channel.Requests[1]));
        Assert.Equal("01 06 00 35 01 00 98 54", Crc16Helper.BytesToHex(channel.Requests[2]));

        Assert.False(await io.SetBitmaskAsync(0x10000)); // 超出 16 路
        Assert.Equal(3, channel.Requests.Count);
    }

    [Fact]
    public async Task SetChannelsAsync_MergesContiguousChangesIntoFc15_AndNeverTouchesGapChannels()
    {
        // 改通道 3/4 与 9/10（中间 5~8 不在改动集合里）：按连续段拆成两个 FC0F，
        // 段外通道完全不写、也无需先读回输出。
        var echo34 = Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x0F, 0x00, 0x02, 0x00, 0x02 });
        var echo910 = Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x0F, 0x00, 0x08, 0x00, 0x02 });
        var channel = new FakeChannel()
            .Enqueue(echo34)
            .Enqueue(echo910);

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelsAsync(new[]
        {
            (3, true), (4, true), (9, false), (10, false)
        }));

        Assert.Equal(2, channel.Requests.Count);
        // 通道 3/4：地址 2、数量 2、位图 bit0=通道3=1、bit1=通道4=1 → 0x03
        Assert.Equal(
            HhcR4I4DController.BuildWriteMultipleCoilsRequest(0x01, 0x0002, 2, new byte[] { 0x03 }),
            channel.Requests[0]);
        // 通道 9/10：地址 8、数量 2、两位都 OFF → 0x00
        Assert.Equal(
            HhcR4I4DController.BuildWriteMultipleCoilsRequest(0x01, 0x0008, 2, new byte[] { 0x00 }),
            channel.Requests[1]);
    }

    [Fact]
    public async Task SetChannelsAsync_IsolatedSingleChannelUsesFc05_WithoutReadback()
    {
        var channel = new FakeChannel { EchoWrites = true }
            .Enqueue(Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x0F, 0x00, 0x02, 0x00, 0x02 }));

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        // 3/4 连续走一帧 FC0F；9 孤立走 FC05。
        Assert.True(await io.SetChannelsAsync(new[] { (9, true), (4, true), (3, true) }));

        Assert.Equal(2, channel.Requests.Count);
        Assert.Equal(
            HhcR4I4DController.BuildWriteMultipleCoilsRequest(0x01, 0x0002, 2, new byte[] { 0x03 }),
            channel.Requests[0]);
        Assert.Equal(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0008, true), channel.Requests[1]);
    }

    [Fact]
    public async Task SetChannelsAsync_FallsBackToSingleCoilWrites_WhenBatchWriteNotAcknowledged()
    {
        var channel = new FakeChannel { EchoWrites = true }
            .Enqueue((byte[]?)null)   // 连续段 3/4 的 FC0F 第一次无应答
            .Enqueue((byte[]?)null);  // FC0F 重试仍无应答

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelsAsync(new[] { (3, true), (4, true), (9, true) }));

        // 2 次 FC0F 尝试 + 对段内 3/4 逐路 FC05 兜底 + 孤立通道 9 的 FC05
        Assert.Equal(5, channel.Requests.Count);
        Assert.Equal(0x0F, channel.Requests[0][1]);
        Assert.Equal(0x0F, channel.Requests[1][1]);
        Assert.Equal(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0002, true), channel.Requests[2]);
        Assert.Equal(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0003, true), channel.Requests[3]);
        Assert.Equal(HhcR4I4DController.BuildWriteSingleCoilRequest(0x01, 0x0008, true), channel.Requests[4]);
    }

    // ── 通道模式 / 参数寄存器 ──────────────────────────────────────────

    [Fact]
    public async Task SetAndReadChannelMode_UsesHoldingRegister0x0096()
    {
        var channel = new FakeChannel()
            .Enqueue(HhcR4I4DController.BuildWriteSingleRegisterRequest(0x01, 0x0096, 1))
            .Enqueue(Crc16Helper.HexToBytes("01030200017984"));

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelModeAsync(1, IoChannelMode.Link));
        Assert.Equal(IoChannelMode.Link, await io.ReadChannelModeAsync(1));

        Assert.Equal("01 06 00 96 00 01 A8 26", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 03 00 96 00 01 64 26", Crc16Helper.BytesToHex(channel.Requests[1]));
    }

    [Fact]
    public async Task ReadChannelMode_RejectsUnknownModeValue()
    {
        var channel = new FakeChannel()
            .Enqueue(Crc16Helper.AppendModbusCrc(new byte[] { 0x01, 0x03, 0x02, 0x00, 0x09 }));

        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.Null(await io.ReadChannelModeAsync(1));
    }

    [Fact]
    public async Task SetCommTimeout_MatchesManualExampleAndRejectsInvalid()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetCommTimeoutAsync(10.0));
        Assert.Equal("01 06 00 30 00 64 88 2E", Crc16Helper.BytesToHex(channel.Requests[0]));

        Assert.False(await io.SetCommTimeoutAsync(-1));
        Assert.False(await io.SetCommTimeoutAsync(double.NaN));
        Assert.Single(channel.Requests);
    }

    [Fact]
    public async Task SetInputUpload_MatchesManualExamples()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetInputUploadAsync(1));
        Assert.True(await io.SetInputUploadAsync(100));

        Assert.Equal("01 06 00 31 00 01 19 C5", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 06 00 31 00 64 D9 EE", Crc16Helper.BytesToHex(channel.Requests[1]));
    }

    [Fact]
    public async Task WriteHoldingRegister_SupportsSlaveAddressAndBaudRateRegisters()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        Assert.True(await io.WriteHoldingRegisterAsync(HhcR4I4DController.RegSlaveAddress, 2));
        Assert.True(await io.WriteHoldingRegisterAsync(HhcR4I4DController.RegBaudRate, 3));

        Assert.Equal("01 06 00 32 00 02 A9 C4", Crc16Helper.BytesToHex(channel.Requests[0]));
        Assert.Equal("01 06 00 33 00 03 39 C4", Crc16Helper.BytesToHex(channel.Requests[1]));
    }

    [Fact]
    public async Task ReadInputRegisters_UsesFc04AndParsesManualResponse()
    {
        var channel = new FakeChannel().Enqueue(Crc16Helper.HexToBytes("010402000178F0"));
        await using var io = new HhcR4I4DController(channel);
        await io.ConnectAsync("COM1");

        var registers = await io.ReadInputRegistersAsync(0x0000, 1);

        Assert.Equal(new ushort[] { 1 }, registers);
        Assert.Equal("01 04 00 00 00 01 31 CA", Crc16Helper.BytesToHex(channel.Requests[0]));
    }

    [Fact]
    public async Task SlaveAddress_IsUsedInFrames()
    {
        var channel = new FakeChannel { EchoWrites = true };
        await using var io = new HhcR4I4DController(channel) { SlaveAddress = 0x02 };
        await io.ConnectAsync("COM1");

        Assert.True(await io.SetChannelAsync(1, true));
        Assert.Equal(0x02, channel.Requests[0][0]);
        Assert.Equal(HhcR4I4DController.BuildWriteSingleCoilRequest(0x02, 0x0000, true),
            channel.Requests[0]);
    }

    // ── Mock ───────────────────────────────────────────────────────────

    [Fact]
    public async Task MockIo_ImplementsInputsOutputsBitmaskAndModes()
    {
        var state = new MockHardwareState();
        var mock = new MockIOController(state);
        await mock.ConnectAsync("MOCK");

        Assert.True(await mock.SetBitmaskAsync(0x05));
        var masked = await mock.ReadOutputsAsync();
        Assert.Equal(16, masked!.Length);
        Assert.Equal(new[] { true, false, true }, masked.Take(3));
        Assert.All(masked.Skip(3), x => Assert.False(x));

        state.Input2Active = true;
        Assert.Equal(new[] { false, true, false, false, false, false, false, false }, await mock.ReadInputsAsync());

        Assert.True(await mock.SetAllAsync(true));
        Assert.Equal(Enumerable.Repeat(true, 16), await mock.ReadOutputsAsync());

        Assert.True(await mock.SetChannelModeAsync(2, IoChannelMode.Cycle));
        Assert.Equal(IoChannelMode.Cycle, await mock.ReadChannelModeAsync(2));

        Assert.True(await mock.SetCommTimeoutAsync(5));
        Assert.Equal(5.0, state.IoCommTimeoutSeconds);
        Assert.True(await mock.SetInputUploadAsync(1));
        Assert.Equal(1, state.IoInputUploadMode);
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

            // 写命令（FC05/06/0F）默认按 Modbus 标准回显
            if (EchoWrites && request.Length >= 2 && request[1] is 0x05 or 0x06)
                return Task.FromResult<byte[]?>((byte[])request.Clone());

            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : null);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
