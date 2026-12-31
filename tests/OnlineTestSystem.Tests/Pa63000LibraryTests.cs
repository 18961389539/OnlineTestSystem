using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>PA63000 变频电源完整通信库测试：设定值回读、状态解码、单项测量与软件复位。</summary>
public class Pa63000LibraryTests
{
    private static async Task<(Pa63000AcPowerSource Source, FakeChannel Channel)> ConnectAsync(params byte[]?[] frames)
    {
        var channel = new FakeChannel().Enqueue(frames);
        var source = new Pa63000AcPowerSource(channel);
        await source.ConnectAsync("COM3");
        channel.Requests.Clear();
        return (source, channel);
    }

    private static byte[] Reply(byte opcode, uint data)
        => Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, opcode, data);

    [Fact]
    public async Task ReadSetpoints_ReadsTargetFrequencyVoltagesAndMaxCurrent()
    {
        var (source, channel) = await ConnectAsync(
            Reply(Pa63000AcPowerSource.OpTargetFrequency, 600),
            Reply(Pa63000AcPowerSource.OpHighRangeVoltage, 2400),
            Reply(Pa63000AcPowerSource.OpAutoRangeVoltage, 1200),
            Reply(Pa63000AcPowerSource.OpMaxCurrent, 30000));
        await using var _ = source;

        Assert.Equal(60.0, await source.ReadTargetFrequencyAsync());
        Assert.Equal(240.0, await source.ReadHighRangeVoltageAsync());
        Assert.Equal(120.0, await source.ReadAutoRangeVoltageAsync());
        Assert.Equal(30.0, await source.ReadMaxCurrentAsync());

        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpTargetFrequency, 0), channel.Requests[0]);
        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpHighRangeVoltage, 0), channel.Requests[1]);
        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpAutoRangeVoltage, 0), channel.Requests[2]);
        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpMaxCurrent, 0), channel.Requests[3]);
    }

    [Fact]
    public async Task ReadOutputStatus_DecodesStatusBytes()
    {
        // 字节 0 电流过载=1、字节 1 电源故障=0、字节 2 高低档=1、字节 3 是否输出=1
        var (source, _) = await ConnectAsync(
            Reply(Pa63000AcPowerSource.OpOutputStatus, 0x01010001),
            Reply(Pa63000AcPowerSource.OpOutputStatus, 0x00000000));
        await using var __ = source;

        Pa63000OutputStatus? status = await source.ReadOutputStatusAsync();
        Assert.NotNull(status);
        Assert.Equal(0x01010001u, status!.Raw);
        Assert.True(status.IsCurrentOverload);
        Assert.False(status.IsPowerFault);
        Assert.True(status.IsHighRange);
        Assert.True(status.IsOutputOn);

        Pa63000OutputStatus? idle = await source.ReadOutputStatusAsync();
        Assert.False(idle!.IsCurrentOverload);
        Assert.False(idle.IsOutputOn);
    }

    [Fact]
    public async Task ReadOutputStatus_ReturnsNullWhenNoReply()
    {
        var (source, _) = await ConnectAsync();
        await using var __ = source;
        Assert.Null(await source.ReadOutputStatusAsync());
    }

    [Fact]
    public async Task ReadMeasurement_ScalesPerManualAndRejectsUnknownKind()
    {
        var (source, channel) = await ConnectAsync(
            Reply((byte)Pa63000MeasurementKind.Vrms, 2200),
            Reply((byte)Pa63000MeasurementKind.Vrms, 2200),
            Reply((byte)Pa63000MeasurementKind.Freq, 500),
            Reply((byte)Pa63000MeasurementKind.Pf, 980));
        await using var _ = source;

        Assert.Equal(220.0, await source.ReadMeasurementAsync(Pa63000MeasurementKind.Vrms));
        Assert.Equal(2200u, await source.ReadMeasurementRawAsync(Pa63000MeasurementKind.Vrms));
        Assert.Equal(50.0, await source.ReadMeasurementAsync(Pa63000MeasurementKind.Freq));
        Assert.Equal(0.980, await source.ReadMeasurementAsync(Pa63000MeasurementKind.Pf));

        Assert.Null(await source.ReadMeasurementAsync((Pa63000MeasurementKind)0x70));
        Assert.Null(await source.ReadMeasurementRawAsync((Pa63000MeasurementKind)0x70));
        Assert.Equal(4, channel.Requests.Count);
        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, (byte)Pa63000MeasurementKind.Freq, 0), channel.Requests[2]);
    }

    [Fact]
    public void TryScaleMeasurement_MatchesProtocolTestValues()
    {
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Irms, 1250, out double irms));
        Assert.Equal(1.25, irms, 3);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Vrms, 2200, out double vrms));
        Assert.Equal(220.0, vrms, 1);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Ipeak, 1768, out double ipeak));
        Assert.Equal(1.768, ipeak, 3);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Vpeak, 3111, out double vpeak));
        Assert.Equal(311.1, vpeak, 1);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Pva, 2750, out double pva));
        Assert.Equal(275.0, pva, 1);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Pw, 2695, out double pw));
        Assert.Equal(269.5, pw, 1);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Pf, 980, out double pf));
        Assert.Equal(0.980, pf, 3);
        Assert.True(Pa63000AcPowerSource.TryScaleMeasurement(Pa63000MeasurementKind.Freq, 500, out double freq));
        Assert.Equal(50.0, freq, 1);
        Assert.False(Pa63000AcPowerSource.TryScaleMeasurement((Pa63000MeasurementKind)0x70, 1, out _));
    }

    [Fact]
    public async Task ReadSerialNumber_ReadsOpcode4A()
    {
        var (source, channel) = await ConnectAsync(Reply(Pa63000AcPowerSource.OpSerialNumber, 0x00012345u));
        await using var _ = source;

        Assert.Equal(0x00012345u, await source.ReadSerialNumberAsync());
        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpSerialNumber, 0), channel.Requests.Single());
    }

    [Fact]
    public async Task SoftwareReset_SendsResetFrameWithoutExpectingReply()
    {
        var (source, channel) = await ConnectAsync();
        await using var _ = source;

        Assert.True(await source.SoftwareResetAsync());
        Assert.Equal(Pa63000AcPowerSource.BuildFrame(1, Pa63000AcPowerSource.CommandReset, 0, 0), channel.Requests.Single());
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
            RawFrameLogged?.Invoke($"TX[{PortName}]: {request.Length} bytes");
            return Task.FromResult(_responses.Count > 0 ? _responses.Dequeue() : null);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
