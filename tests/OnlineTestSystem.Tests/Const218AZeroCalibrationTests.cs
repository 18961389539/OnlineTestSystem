using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// CONST218A 仪表内零点清零（PRESsure:ZERO）的协议层测试：
/// 用假串口按指令序列应答，不依赖真实仪表即可验证指令顺序、固件/表压门槛与错误队列判定。
/// </summary>
public class Const218AZeroCalibrationTests
{
    [Fact]
    public async Task ZeroModuleAsync_SendsZeroAndChecksErrorQueue_OnSupportedGauge()
    {
        var channel = new ScriptedChannel().Enqueue(
            "DPG_V4.0.01.03",   // SYSTem:VERSion?
            "G",                // PRESsure:PTYPe?
            null,               // *CLS（无返回）
            null,               // PRESsure:ZERO（无返回）
            "0,\"No error\"");  // SYSTem:ERRor?
        await using var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(
            new[] { "SYSTem:VERSion?", "PRESsure:PTYPe?", "*CLS", "PRESsure:ZERO", "SYSTem:ERRor?" },
            channel.Commands);
    }

    [Fact]
    public async Task ZeroModuleAsync_RefusesOldFirmware_WithoutSendingZero()
    {
        var channel = new ScriptedChannel().Enqueue("DPG_V4.0.01.00");
        await using var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.Equal(PressureZeroOutcome.Unsupported, result.Outcome);
        Assert.Equal(new[] { "SYSTem:VERSion?" }, channel.Commands);
    }

    [Fact]
    public async Task ZeroModuleAsync_RefusesAbsoluteGauge_WithoutSendingZero()
    {
        var channel = new ScriptedChannel().Enqueue("DPG_V4.0.01.03", "A");
        await using var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.Equal(PressureZeroOutcome.Unsupported, result.Outcome);
        Assert.DoesNotContain("PRESsure:ZERO", channel.Commands);
    }

    [Fact]
    public async Task ZeroModuleAsync_ContinuesWhenVersionReplyIsSilent_AndReliesOnErrorQueue()
    {
        // 旧固件可能不认 SYSTem:VERSion?；拿不到版本时仍按错误队列兜底，指令被拒会返回 DeviceError。
        var channel = new ScriptedChannel().Enqueue(
            null, "G", null, null, "0,\"No error\"");
        await using var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.True(result.Succeeded);
        Assert.Contains("PRESsure:ZERO", channel.Commands);
    }

    [Fact]
    public async Task ZeroModuleAsync_ReportsDeviceError_WhenErrorQueueIsNotEmpty()
    {
        var channel = new ScriptedChannel().Enqueue(
            "DPG_V4.0.01.03", "G", null, null, "-200,\"Execution error\"");
        await using var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.Equal(PressureZeroOutcome.DeviceError, result.Outcome);
        Assert.Contains("-200", result.Message);
    }

    [Fact]
    public async Task ZeroModuleAsync_ReportsCommunicationError_WhenErrorQueueIsSilent()
    {
        var channel = new ScriptedChannel().Enqueue("DPG_V4.0.01.03", "G", null, null, null);
        await using var meter = new Const218APressureMeter(channel);
        await meter.ConnectAsync("COM6");

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.Equal(PressureZeroOutcome.CommunicationError, result.Outcome);
    }

    [Fact]
    public async Task ZeroModuleAsync_DoesNotTouchChannel_WhenDisconnected()
    {
        var channel = new ScriptedChannel();
        await using var meter = new Const218APressureMeter(channel);

        PressureZeroResult result = await meter.ZeroModuleAsync();

        Assert.Equal(PressureZeroOutcome.NotConnected, result.Outcome);
        Assert.Empty(channel.Commands);
    }

    [Theory]
    [InlineData("DPG_V4.0.01.03", 4, 0, 1, 3)]
    [InlineData("APP V4.0.01.03\r\n", 4, 0, 1, 3)]
    [InlineData("4.0.1.3", 4, 0, 1, 3)]
    [InlineData("DPG_V4.0.01.03 (MOCK)", 4, 0, 1, 3)]
    public void TryParseFirmwareVersion_ParsesStandardReplies(
        string raw, int major, int minor, int build, int revision)
    {
        Assert.True(Const218APressureMeter.TryParseFirmwareVersion(raw, out Version version));
        Assert.Equal(new Version(major, minor, build, revision), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("V4.0")]
    [InlineData("not-a-version")]
    public void TryParseFirmwareVersion_RejectsUnparsableReplies(string? raw)
    {
        Assert.False(Const218APressureMeter.TryParseFirmwareVersion(raw, out _));
    }

    [Theory]
    [InlineData("0,\"No error\"", true)]
    [InlineData("+0,\"No error\"", true)]
    [InlineData("0", true)]
    [InlineData("0 No error", true)]
    [InlineData("-200,\"Execution error\"", false)]
    [InlineData("120,\"Command parameter error\"", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsNoErrorResponse_ClassifiesErrorQueueReplies(string? raw, bool expected)
    {
        Assert.Equal(expected, Const218APressureMeter.IsNoErrorResponse(raw));
    }

    /// <summary>记录发送指令并按队列吐出应答的假串口通道。</summary>
    private sealed class ScriptedChannel : ISerialChannel
    {
        private readonly Queue<string?> _responses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public List<string> Commands { get; } = new();

        public event Action<string>? RawFrameLogged;

        public ScriptedChannel Enqueue(params string?[] responses)
        {
            foreach (string? response in responses) _responses.Enqueue(response);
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
            => Task.FromResult<byte[]?>(null);

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Commands.Add(command);
            RawFrameLogged?.Invoke($"TX[{PortName}]: {command}");
            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
