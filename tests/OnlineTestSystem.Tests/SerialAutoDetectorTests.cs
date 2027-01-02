using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 自动探测器协议回归测试：用假通道注入真实帧应答，验证端口/波特率/停止位/从站识别、
/// CRC 严格校验与端口认领去重，不依赖物理串口。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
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
        // 手册表 2.1：通道 1 = 0x0000，8 进 8 出卡读 0x0000 起 8 路线圈
        Assert.Contains(fake.Requests, r => BitConverter.ToString(r) == "01-01-00-00-00-08-3D-CC");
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
        // 应答地址永远与请求从站不一致：1 号请求回 2 号帧，其余请求回 9 号帧
        var fake = new FakeProbeChannel((_, _, _, request) =>
            BuildIoResponse((byte)(request[0] == 0x01 ? 0x02 : 0x09), 0x00));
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
    public async Task DetectElectric_FastPathUsesDefaultSlaveTwo()
    {
        // FromSettings(Electric) 默认从站 2：首选参数快路径直接按 02 发帧并命中
        var fake = new FakeProbeChannel((port, baud, _, request) =>
            port == "COM2" && baud == 9600 && BitConverter.ToString(request) == "02-03-10-00-00-0A-C1-3E"
                ? BuildElectricResponse(0x02, 220.5f, 1.25f, 275.6f, 0.99f)
                : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM1", "COM2" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.Electric,
            SerialConnectionParams.FromSettings(DeviceKind.Electric, "COM2"));

        Assert.NotNull(hit);
        Assert.Equal((byte)0x02, hit!.Parameters.SlaveAddress);
        Assert.Equal("COM2", hit.Parameters.PortName);
        Assert.Single(fake.OpenCalls);
    }

    [Fact]
    public async Task DetectTempHumi_ValidatesPhysicalRanges()
    {
        // 温湿度协议：温度原始值 = 温度×100 + 2000，4250 → 22.5℃
        var fake = new FakeProbeChannel((_, _, _, _) => BuildTempHumiResponse(0x01, 4250, 6025, 10130));
        var normal = new SerialDeviceDetector(() => new[] { "COM4" }, () => fake);
        var hit = await normal.DetectAsync(DeviceKind.TempHumi);
        Assert.NotNull(hit);
        Assert.Contains("T=22.5", hit!.Summary);

        // 15000 → 130℃ 超出物理区间，必须拒绝
        var bogus = new FakeProbeChannel((_, _, _, _) => BuildTempHumiResponse(0x01, 15000, 6025, 10130));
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
    public async Task DetectPowerSupply_RtuFindsFc04Response()
    {
        var fake = new FakeProbeChannel((port, baud, _, request) =>
            port == "COM6" && baud == 9600 && BitConverter.ToString(request) == "01-04-03-E8-00-02-F1-BB"
                ? Crc16Helper.HexToBytes("0104040ED8010078C7")
                : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM6" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.PowerSupply,
            SerialConnectionParams.FromSettings(DeviceKind.PowerSupply, "COM6"));

        Assert.NotNull(hit);
        Assert.Equal(DeviceKind.PowerSupply, hit!.Device);
        Assert.Equal(PowerSupplyProtocol.ModbusRtu, hit.Parameters.Protocol);
        Assert.Contains("Vraw=3800", hit.Summary);
    }

    [Fact]
    public async Task DetectPowerSupply_ScpiQueriesVoltageAndCurrent()
    {
        var fake = new FakeProbeChannel(
            (_, _, _, _) => null,
            (port, baud, _, command) =>
                port == "COM6" && baud == 9600 && command == "MEAS:VOLT?" ? "38.000\r\n"
                : port == "COM6" && baud == 9600 && command == "MEAS:CURR?" ? "25.600\r\n"
                : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM6" }, () => fake);

        var hit = await detector.DetectAsync(DeviceKind.PowerSupply);

        Assert.NotNull(hit);
        Assert.Equal(PowerSupplyProtocol.Scpi, hit!.Parameters.Protocol);
        Assert.Contains("V=38", hit.Summary);
    }

    [Fact]
    public async Task DetectAcPowerSource_ReadsStatusAndFrequency()
    {
        var statusResponse = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x01010000);
        var freqResponse = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 500);

        var fake = new FakeProbeChannel((port, baud, _, request) =>
            port == "COM6" && baud == 9600 && request.Length == 8 && request[1] == Pa63000AcPowerSource.CommandRead
                ? request[2] switch
                {
                    Pa63000AcPowerSource.OpOutputStatus => statusResponse,
                    Pa63000AcPowerSource.OpFreq => freqResponse,
                    _ => null
                }
                : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM6" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.AcPowerSource,
            SerialConnectionParams.FromSettings(DeviceKind.AcPowerSource, "COM6"));

        Assert.NotNull(hit);
        Assert.Equal(DeviceKind.AcPowerSource, hit!.Device);
        Assert.Contains("freq=50.0Hz", hit.Summary);
    }

    [Fact]
    public async Task DetectAcPowerSource_RejectsBadChecksumOrInvalidStatusBytes()
    {
        var badChecksum = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x01010000);
        badChecksum[7] ^= 0xFF;
        var fakeBad = new FakeProbeChannel((_, _, _, request) =>
            request.Length == 8 && request[2] == Pa63000AcPowerSource.OpOutputStatus ? badChecksum : null);
        var detectorBad = new SerialDeviceDetector(() => new[] { "COM6" }, () => fakeBad);
        Assert.Null(await detectorBad.DetectAsync(DeviceKind.AcPowerSource));

        // 状态字节出现 0/1 以外的值：不是变频电源
        var invalidStatus = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x02000000);
        var fakeInvalid = new FakeProbeChannel((_, _, _, request) =>
            request.Length == 8 && request[2] == Pa63000AcPowerSource.OpOutputStatus ? invalidStatus : null);
        var detectorInvalid = new SerialDeviceDetector(() => new[] { "COM6" }, () => fakeInvalid);
        Assert.Null(await detectorInvalid.DetectAsync(DeviceKind.AcPowerSource));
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

        var hits = await detector.DetectAllAsync();

        var single = Assert.Single(hits);
        Assert.Equal(DeviceKind.Io, single.Device);
        Assert.Equal("COM2", single.Parameters.PortName);
    }

    [Fact]
    public async Task DetectAll_FastPathAvoidsFullScanWhenAllDevicesMatch()
    {
        var statusResponse = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x01010000);
        var freqResponse = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 500);
        var fake = new FakeProbeChannel(
            (port, baud, stopBits, request) => port switch
            {
                "COM2" when baud == 38400 => BuildIoResponse(0x01, 0x00),
                "COM5" when baud == 19200 => BuildElectricResponse(0x01, 220.5f, 1.25f, 275.6f, 0.99f),
                "COM4" when baud == 9600 => BuildTempHumiResponse(0x01, 2255, 6025, 10130),
                "COM6" when baud == 9600 && request[0] == 0x01 && request[1] == 0x04
                    => Crc16Helper.HexToBytes("0104040ED8010078C7"),
                "COM1" when baud == 9600 && stopBits == StopBits.One
                            && request.Length == 8 && request[1] == Pa63000AcPowerSource.CommandRead
                    => request[2] switch
                    {
                        Pa63000AcPowerSource.OpOutputStatus => statusResponse,
                        Pa63000AcPowerSource.OpFreq => freqResponse,
                        _ => null
                    },
                _ => null
            },
            (port, baud, stopBits, _) =>
                port == "COM3" && baud == 9600 && stopBits == StopBits.Two ? "-16.820,KPA\r\n" : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM1", "COM2", "COM3", "COM4", "COM5", "COM6" }, () => fake);

        var preferred = new Dictionary<DeviceKind, SerialConnectionParams>
        {
            [DeviceKind.Io] = new("COM2", 38400),
            [DeviceKind.Electric] = new("COM5", 19200),
            [DeviceKind.Pressure] = new("COM3", 9600, StopBits: StopBits.Two),
            [DeviceKind.TempHumi] = new("COM4", 9600),
            [DeviceKind.PowerSupply] = new("COM6", 9600),
            [DeviceKind.AcPowerSource] = new("COM1", 9600)
        };

        var hits = await detector.DetectAllAsync(preferred);

        Assert.Equal(6, hits.Count);
        Assert.Equal(6, fake.OpenCalls.Count); // 每台设备仅快路径打开一次，无全量扫描
    }

    [Fact]
    public async Task DetectPressure_RetriesWhenFirstQueryIsDropped()
    {
        // 现场 218A 刚打开端口后的首帧查询可能被丢弃，第二次查询才返回数据。
        int calls = 0;
        var fake = new FakeProbeChannel(
            (_, _, _, _) => null,
            (port, baud, stopBits, command) =>
                port == "COM6" && baud == 9600 && stopBits == StopBits.Two && command == "PRESsure? 1"
                && Interlocked.Increment(ref calls) >= 2
                    ? "-0.061,kPa\r\n"
                    : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM6" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.Pressure,
            SerialConnectionParams.FromSettings(DeviceKind.Pressure, "COM6"));

        Assert.NotNull(hit);
        Assert.Equal("COM6", hit!.Parameters.PortName);
        Assert.Equal(2, calls);
        Assert.Contains("0.061", hit.Summary);
    }

    [Fact]
    public async Task DetectAll_AllowsCompatibleModbusSlavesOnSamePort()
    {
        // 4I4D（从站 1）与 ZWD415（从站 2）同接 COM2：线路参数一致、从站地址不同，应同时被识别。
        var fake = new FakeProbeChannel((port, baud, stopBits, request) =>
        {
            if (port != "COM2" || baud != 9600 || stopBits != StopBits.One) return null;
            return (request[0], request[1]) switch
            {
                (0x01, 0x01) => BuildIoResponse(0x01, 0x00),
                (0x02, 0x03) => BuildElectricResponse(0x02, 220.5f, 1.25f, 275.6f, 0.99f),
                _ => null
            };
        });
        var detector = new SerialDeviceDetector(() => new[] { "COM2" }, () => fake);

        var hits = await detector.DetectAllAsync();

        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.Device == DeviceKind.Io && h.Parameters.PortName == "COM2"
                                   && h.Parameters.SlaveAddress == 1);
        Assert.Contains(hits, h => h.Device == DeviceKind.Electric && h.Parameters.PortName == "COM2"
                                   && h.Parameters.SlaveAddress == 2);
    }

    [Fact]
    public async Task DetectPressure_ZeroKpaAfterCalibration_MatchesOnFastPath()
    {
        // 零点校准后仪表通大气的稳定读数就是 0.000 kPa：必须被快路径直接认出，
        // 否则每次启动都会探测失败并掉进全量扫描（实测拖慢启动 25~60 秒）。
        var fake = new FakeProbeChannel(
            (_, _, _, _) => null,
            (port, baud, stopBits, command) =>
                port == "COM6" && baud == 9600 && stopBits == StopBits.Two && command == "PRESsure? 1"
                    ? "0.000,kPa\r\n"
                    : null);
        var detector = new SerialDeviceDetector(() => new[] { "COM1", "COM6" }, () => fake);

        var hit = await detector.DetectAsync(
            DeviceKind.Pressure,
            SerialConnectionParams.FromSettings(DeviceKind.Pressure, "COM6"));

        Assert.NotNull(hit);
        Assert.Equal("COM6", hit!.Parameters.PortName);
        Assert.Contains("0.000", hit.Summary);
        Assert.Single(fake.OpenCalls); // 快路径一次命中，没有进入全量扫描
    }

    [Fact]
    public async Task DetectAll_StopsFallbackScanWhenBudgetExceeded()
    {
        // 某设备离线/不应答时，全量兜底扫描必须有上限：否则端口×波特率×从站的超时会拖住启动。
        // 不限时的全量扫描至少要打开端口 5(快路径)+8端口×6波特率×≥1=53 次；
        // 这里只看“预算到点后没有继续把端口/波特率扫完”，不卡死墙钟上限，避免满载下误报。
        var fake = new FakeProbeChannel(probeDelayMs: 5);
        var ports = new[] { "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8" };
        var detector = new SerialDeviceDetector(() => ports, () => fake);
        var preferred = new Dictionary<DeviceKind, SerialConnectionParams>
        {
            [DeviceKind.Io] = new("COM1", 9600),
            [DeviceKind.Electric] = new("COM2", 9600),
            [DeviceKind.Pressure] = new("COM3", 9600, StopBits: StopBits.Two),
            [DeviceKind.PowerSupply] = new("COM4", 9600),
            [DeviceKind.AcPowerSource] = new("COM5", 9600)
        };

        // 用“端口打开次数”作判据而不是墙钟：并行全量测试把线程池压满时，
        // 墙钟断言会抖动；不限时全量扫描至少要开 5(快路径)+8端口×6波特率×≥1=53 次端口，
        // 到点停止时只会停在远小于这个数的地方。
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var hits = await detector.DetectAllAsync(
            preferred,
            ct: default,
            scanBudget: TimeSpan.FromMilliseconds(60));
        watch.Stop();

        Assert.Empty(hits);
        Assert.True(fake.OpenCalls.Count < 25,
            $"fallback scan opened ports {fake.OpenCalls.Count} times (elapsed {watch.Elapsed.TotalMilliseconds:F0} ms); it did not stop at the scan budget");
        Assert.NotEmpty(fake.OpenCalls);
    }

    [Fact]
    public async Task DetectAll_CorrectsWrongConfiguredPortsWithinBudget()
    {
        // 真机 HIL 复现：218A 与变频电源被配错端口（都指向 COM1），其余四台配置正确。
        // 预算内必须能纠偏到 COM6 的 218A 与 COM3 的变频电源。旧实现按「端口×波特率×从站」
        // 深度扫描，预算先在 COM2/COM1/COM5 上耗尽，COM6 上的 218A 永远轮不到。
        var statusResponse = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x01010000);
        var freqResponse = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 500);
        var fake = new FakeProbeChannel(
            (port, baud, stopBits, request) =>
            {
                if (port == "COM2" && baud == 9600 && stopBits == StopBits.One)
                {
                    if (request[0] == 0x01 && request[1] == 0x01) return BuildIoResponse(0x01, 0x00);
                    if (request[0] == 0x02 && request[1] == 0x03) return BuildElectricResponse(0x02, 0f, 0f, 0f, 0f);
                }
                if (port == "COM5" && baud == 9600 && request[0] == 0x01 && request[1] == 0x04)
                    return Crc16Helper.HexToBytes("0104040ED8010078C7"); // Vraw=3800, Iraw=256
                if (port == "COM4" && baud == 9600 && stopBits == StopBits.One
                    && request.Length == 8 && request[0] == 0x01 && request[1] == 0x03)
                    return BuildTempHumiResponse(0x01, 2255, 6025, 10130);
                if (port == "COM3" && baud == 9600 && stopBits == StopBits.One
                    && request.Length == 8 && request[1] == Pa63000AcPowerSource.CommandRead)
                {
                    return request[2] switch
                    {
                        Pa63000AcPowerSource.OpOutputStatus => statusResponse,
                        Pa63000AcPowerSource.OpFreq => freqResponse,
                        _ => null
                    };
                }
                return null;
            },
            (port, baud, stopBits, command) =>
                port == "COM6" && baud == 9600 && stopBits == StopBits.Two && command == "PRESsure? 1"
                    ? "0.000,KPA\r\n"
                    : null,
            probeDelayMs: 20);
        var detector = new SerialDeviceDetector(
            () => new[] { "COM1", "COM2", "COM3", "COM4", "COM5", "COM6" }, () => fake);
        var preferred = new Dictionary<DeviceKind, SerialConnectionParams>
        {
            [DeviceKind.Io] = new("COM2", 9600, SlaveAddress: 1),
            [DeviceKind.Electric] = new("COM2", 9600, SlaveAddress: 2),
            [DeviceKind.Pressure] = new("COM1", 9600, StopBits: StopBits.Two),
            [DeviceKind.PowerSupply] = new("COM5", 9600),
            [DeviceKind.AcPowerSource] = new("COM1", 9600),
            [DeviceKind.TempHumi] = new("COM4", 9600)
        };

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var hits = await detector.DetectAllAsync(
            preferred,
            ct: default,
            scanBudget: TimeSpan.FromMilliseconds(1500));
        watch.Stop();

        Assert.Equal(6, hits.Count);
        Assert.Contains(hits, h => h.Device == DeviceKind.Pressure && h.Parameters.PortName == "COM6");
        Assert.Contains(hits, h => h.Device == DeviceKind.AcPowerSource && h.Parameters.PortName == "COM3");
        Assert.Contains(hits, h => h.Device == DeviceKind.Io && h.Parameters.PortName == "COM2");
        Assert.Contains(hits, h => h.Device == DeviceKind.Electric && h.Parameters.SlaveAddress == 2);
        Assert.Contains(hits, h => h.Device == DeviceKind.PowerSupply && h.Parameters.PortName == "COM5");
        Assert.Contains(hits, h => h.Device == DeviceKind.TempHumi && h.Parameters.PortName == "COM4");
        Assert.True(watch.ElapsedMilliseconds < 1400,
            $"detection took {watch.ElapsedMilliseconds} ms; preferred sweep should stay well inside the 1.5 s budget");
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
        Func<string, int, StopBits, string, string?>? lineHandler = null,
        int probeDelayMs = 0) : ISerialProbeChannel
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

        public async Task<byte[]?> ProbeBytesAsync(byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default)
        {
            if (probeDelayMs > 0) await Task.Delay(probeDelayMs, ct);
            Requests.Add(request);
            return bytesHandler?.Invoke(_port, _baud, _stopBits, request);
        }

        public async Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
        {
            if (probeDelayMs > 0) await Task.Delay(probeDelayMs, ct);
            return lineHandler?.Invoke(_port, _baud, _stopBits, command);
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }
    }
}
