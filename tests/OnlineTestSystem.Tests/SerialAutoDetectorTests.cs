using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 自动探测器协议回归测试：用假通道注入真实帧应答，验证端口/波特率/停止位/从站识别、
/// CRC 严格校验与端口认领去重，不依赖物理串口。
/// </summary>
public class SerialAutoDetectorTests
{
    [Fact]
    public async Task DetectIo_FindsCom2At38400WhenConfiguredPortIsWrong()
    {
        var fake = new FakeProbeChannel((port, baud, stopBits, request) =>
            port == "COM2" && baud == 38400 && stopBits == StopBits.One
                ? BuildIoResponse(0x01, 0x00)
                : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM1", "COM2" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.Io,
            SerialConnectionParams.FromSettings(DeviceKind.Io, "COM1"));

        Assert.NotNull(hit);
        Assert.Equal(DeviceKind.Io, hit!.Device);
        Assert.Equal("COM2", hit.Parameters.PortName);
        Assert.Equal(38400, hit.Parameters.BaudRate);
        Assert.Equal(1, hit.Parameters.SlaveAddress);
        Assert.Contains(fake.Requests, r => BitConverter.ToString(r) == "01-01-00-10-00-04-3C-0C");
    }

    [Fact]
    public async Task DetectIo_RejectsBadCrc()
    {
        var fake = new FakeProbeChannel((_, _, _, _) => BuildIoResponse(0x01, 0x00, new byte[] { 0xFF, 0xFF }));
        var detector = new SerialDeviceDetector(() => new[] { "COM2" }, () => fake);

        Assert.Null(await detector.DetectAsync(DeviceKind.Io));
    }

    [Fact]
    public async Task DetectIo_RejectsFrameFromAnotherSlave()
    {
        var fake = new FakeProbeChannel((_, _, _, _) => BuildIoResponse(0x02, 0x00));
        var detector = new SerialDeviceDetector(() => new[] { "COM2" }, () => fake);

        Assert.Null(await detector.DetectAsync(DeviceKind.Io));
    }

    [Fact]
    public async Task DetectElectric_ParsesFourFloatsAndMatchesSlave()
    {
        var fake = new FakeProbeChannel((_, baud, _, _) =>
            baud == 19200 ? BuildElectricResponse(0x03, 220.5f, 1.25f, 275.6f, 0.99f) : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM5" }, () => fake);

        var hit = await detector.DetectAsync(DeviceKind.Electric);

        Assert.NotNull(hit);
        Assert.Equal(19200, hit!.Parameters.BaudRate);
        Assert.Equal(3, hit.Parameters.SlaveAddress);
        Assert.Contains("V=220.5", hit.Summary);
    }

    [Fact]
    public async Task DetectTempHumi_ValidatesPhysicalRanges()
    {
        var fake = new FakeProbeChannel((_, _, _, _) => BuildTempHumiResponse(0x01, 2255, 6025, 10130));
        var normal = new SerialDeviceDetector(() => new[] { "COM4" }, () => fake);
        var hit = await normal.DetectAsync(DeviceKind.TempHumi);
        Assert.NotNull(hit);
        Assert.Contains("T=22.5", hit!.Summary);

        var bogus = new FakeProbeChannel((_, _, _, _) => BuildTempHumiResponse(0x01, 9999, 6025, 10130));
        var detector = new SerialDeviceDetector(() => new[] { "COM4" }, () => bogus);
        Assert.Null(await detector.DetectAsync(DeviceKind.TempHumi));
    }

    [Fact]
    public async Task DetectPressure_UsesTwoStopBitsAndKpaUnit()
    {
        var fake = new FakeProbeChannel(
            (_, _, _, _) => null,
            (port, baud, stopBits, command) =>
                port == "COM3" && baud == 9600 && stopBits == StopBits.Two && command == "PRESsure? 1"
                    ? "-16.820,KPA\r\n"
                    : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM1", "COM3" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.Pressure,
            SerialConnectionParams.FromSettings(DeviceKind.Pressure, "COM1"));

        Assert.NotNull(hit);
        Assert.Equal("COM3", hit!.Parameters.PortName);
        Assert.Equal(StopBits.Two, hit.Parameters.StopBits);
        Assert.Contains("16.820", hit.Summary);
    }

    [Fact]
    public async Task DetectAll_ClaimsEachPortOnce()
    {
        // 同一端口同时按 IO 与电参协议应答：只能有一台设备认领它
        var fake = new FakeProbeChannel((port, baud, _, request) =>
            port == "COM2" && baud == 38400 && request[1] == 0x01
                ? BuildIoResponse(0x01, 0x00)
                : port == "COM2" && baud == 38400 && request[1] == 0x03
                    ? BuildElectricResponse(0x01, 220.5f, 1.25f, 275.6f, 0.99f)
                    : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM2" }, () => fake);

        var hits = await detector.DetectAllAsync(includeTempHumi: false);

        var single = Assert.Single(hits);
        Assert.Equal(DeviceKind.Io, single.Device);
        Assert.Equal("COM2", single.Parameters.PortName);
    }

    [Fact]
    public async Task DetectAll_FastPathAvoidsFullScanWhenAllDevicesMatch()
    {
        var fake = new FakeProbeChannel(
            (port, baud, _, request) => port switch
            {
                "COM2" when baud == 38400 => BuildIoResponse(0x01, 0x00),
                "COM5" when baud == 19200 => BuildElectricResponse(0x01, 220.5f, 1.25f, 275.6f, 0.99f),
                "COM4" when baud == 9600 => BuildTempHumiResponse(0x01, 2255, 6025, 10130),
                _ => null
            },
            (port, baud, stopBits, _) =>
                port == "COM3" && baud == 9600 && stopBits == StopBits.Two ? "-16.820,KPA\r\n" : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM1", "COM2", "COM3", "COM4", "COM5" }, () => fake);

        var preferred = new Dictionary<DeviceKind, SerialConnectionParams>
        {
            [DeviceKind.Io] = new("COM2", 38400),
            [DeviceKind.Electric] = new("COM5", 19200),
            [DeviceKind.Pressure] = new("COM3", 9600, StopBits: StopBits.Two),
            [DeviceKind.TempHumi] = new("COM4", 9600)
        };

        var hits = await detector.DetectAllAsync(preferred);

        Assert.Equal(4, hits.Count);
        Assert.Equal(4, fake.OpenCalls.Count); // 每台设备仅快路径打开一次，无全量扫描
    }

    private static byte[] BuildIoResponse(byte slave, byte coils, byte[]? badCrc = null)
    {
        var frame = Crc16Helper.AppendModbusCrc(new[] { slave, (byte)0x01, (byte)0x01, coils });
        if (badCrc != null)
        {
            frame[^2] = badCrc[0];
            frame[^1] = badCrc[1];
        }
        return frame;
    }

    private static byte[] BuildElectricResponse(byte slave, float v, float c, float p, float pf)
    {
        var data = new byte[20];
        WriteBigEndianFloat(data, 0, v);
        WriteBigEndianFloat(data, 4, c);
        WriteBigEndianFloat(data, 8, p);
        WriteBigEndianFloat(data, 16, pf);
        return Crc16Helper.AppendModbusCrc(new[] { slave, (byte)0x03, (byte)20 }.Concat(data).ToArray());
    }

    private static byte[] BuildTempHumiResponse(byte slave, int tempRaw, int humiRaw, int pressRaw)
    {
        var data = new byte[10];
        data[0] = (byte)(tempRaw >> 8);
        data[1] = (byte)(tempRaw & 0xFF);
        data[2] = (byte)(humiRaw >> 8);
        data[3] = (byte)(humiRaw & 0xFF);
        data[8] = (byte)(pressRaw >> 8);
        data[9] = (byte)(pressRaw & 0xFF);
        return Crc16Helper.AppendModbusCrc(new[] { slave, (byte)0x03, (byte)10 }.Concat(data).ToArray());
    }

    private static void WriteBigEndianFloat(byte[] dest, int offset, float value)
    {
        var bytes = BitConverter.GetBytes(value);
        if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
        bytes.CopyTo(dest, offset);
    }

    private sealed class FakeProbeChannel(
        Func<string, int, StopBits, byte[], byte[]?>? bytesHandler = null,
        Func<string, int, StopBits, string, string?>? lineHandler = null) : ISerialProbeChannel
    {
        private string _port = string.Empty;
        private int _baud;
        private StopBits _stopBits = StopBits.One;

        public bool IsOpen { get; private set; }
        public List<(string Port, int Baud, StopBits StopBits)> OpenCalls { get; } = new();
        public List<byte[]> Requests { get; } = new();

        public Task OpenAsync(string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits, CancellationToken ct = default)
        {
            _port = portName;
            _baud = baudRate;
            _stopBits = stopBits;
            IsOpen = true;
            OpenCalls.Add((portName, baudRate, stopBits));
            return Task.CompletedTask;
        }

        public Task CloseAsync()
        {
            IsOpen = false;
            return Task.CompletedTask;
        }

        public Task<byte[]?> ProbeBytesAsync(byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(bytesHandler?.Invoke(_port, _baud, _stopBits, request));
        }

        public Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
            => Task.FromResult(lineHandler?.Invoke(_port, _baud, _stopBits, command));

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }
    }
}
