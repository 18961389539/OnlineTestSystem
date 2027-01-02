using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 六台常驻设备（含温湿度气压传感器 BDSWL）都参与探测与连接：
/// 探测命中即连接；探测无应答时按离线处理，不再用“能打开端口”冒充已连接。
/// </summary>
public class HardwareManagerDetectionTests
{
    [Fact]
    public async Task ApplySettings_ProbesAndConnectsAllResidentDevices()
    {
        var fake = new RecordingProbeChannel();
        var detector = new SerialDeviceDetector(
            () => new[] { "COM250", "COM251", "COM252", "COM253", "COM254", "COM255" },
            () => fake);
        await using var hw = new HardwareManager(detector);
        var logs = new List<string>();
        hw.FrameLogged += msg => { lock (logs) logs.Add(msg); };

        var settings = new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            ComZWD415 = "COM251",
            Com218A = "COM252",
            ComPowerSupply = "COM253",
            ComAcPowerSource = "COM254",
            ComDwsp = "COM255"
        };

        await hw.ApplySettingsAsync(settings, 220);

        // 6 台常驻设备各快连命中一次，全部命中后没有进入全量兜底扫描。
        Assert.Equal(6, fake.OpenCalls.Count);
        Assert.Contains(fake.OpenCalls, c => c.Port == "COM255");
        lock (logs)
        {
            Assert.DoesNotContain(logs, l => l.Contains("scan budget", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(logs, l => l.Contains("AUTO_DETECT[TempHumi]", StringComparison.OrdinalIgnoreCase));
        }
        // 探测命中后 BDSWL 进入真实连接队列（测试替身只模拟探测通道，真实串口不存在时连接失败会如实上报）。
        Assert.Contains(hw.LastConnectionErrors, e => e.StartsWith("BDSWL", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ApplySettings_EnabledTempHumiNotDetected_SkipsConnectAndReportsOffline()
    {
        var fake = new RecordingProbeChannel(tempHumiResponds: false);
        var detector = new SerialDeviceDetector(
            () => new[] { "COM250", "COM251", "COM252", "COM253", "COM254" },
            () => fake);
        await using var hw = new HardwareManager(detector);
        var logs = new List<string>();
        hw.FrameLogged += msg => { lock (logs) logs.Add(msg); };

        var settings = new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            ComZWD415 = "COM251",
            Com218A = "COM252",
            ComPowerSupply = "COM253",
            ComAcPowerSource = "COM254",
            ComDwsp = "COM255"
        };

        await hw.ApplySettingsAsync(settings, 220);

        // 探测无应答：不打开配置端口，不显示已连接，并给出离线原因。
        Assert.False(hw.TempHumi.IsConnected);
        Assert.Contains(hw.LastConnectionErrors, e => e.Contains("BDSWL", StringComparison.OrdinalIgnoreCase));
        lock (logs)
        {
            Assert.DoesNotContain(logs, l => l.Contains("CONNECT_ERR[BDSWL]", StringComparison.OrdinalIgnoreCase));
        }
    }

    private sealed class RecordingProbeChannel(bool tempHumiResponds = true) : ISerialProbeChannel
    {
        private const string IoPort = "COM250";
        private const string ElectricPort = "COM251";
        private const string PressurePort = "COM252";
        private const string PowerSupplyPort = "COM253";
        private const string AcPowerSourcePort = "COM254";
        private const string TempHumiPort = "COM255";

        private readonly byte[] _acStatus = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpOutputStatus, 0x01010000);
        private readonly byte[] _acFreq = Pa63000AcPowerSource.BuildFrame(
            0x01, Pa63000AcPowerSource.CommandRead, Pa63000AcPowerSource.OpFreq, 500);

        private string _port = string.Empty;
        private int _baud;
        private StopBits _stopBits = StopBits.One;

        public bool IsOpen { get; private set; }
        public List<(string Port, int Baud, StopBits StopBits)> OpenCalls { get; } = new();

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
            byte[]? response = null;
            if (_port == IoPort && _baud == 38400 && request.Length >= 2 && request[1] == 0x01)
                response = BuildIoResponse(0x01, 0x00);
            else if (_port == ElectricPort && _baud == 9600 && request.Length >= 2 && request[0] == 0x02 && request[1] == 0x03)
                response = BuildElectricResponse(0x02, 220.5f, 1.25f, 275.6f, 0.99f);
            else if (_port == PowerSupplyPort && _baud == 9600
                     && BitConverter.ToString(request) == "01-04-03-E8-00-02-F1-BB")
                response = Crc16Helper.HexToBytes("0104040ED8010078C7");
            else if (tempHumiResponds && _port == TempHumiPort && _baud == 9600 && request.Length == 8
                     && request[0] == 0x01 && request[1] == 0x03)
                response = BuildTempHumiResponse(0x01, 2255, 6025, 10130);
            else if (_port == AcPowerSourcePort && _baud == 9600 && request.Length == 8
                     && request[1] == Pa63000AcPowerSource.CommandRead)
                response = request[2] switch
                {
                    Pa63000AcPowerSource.OpOutputStatus => _acStatus,
                    Pa63000AcPowerSource.OpFreq => _acFreq,
                    _ => null
                };
            return Task.FromResult(response);
        }

        public Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
        {
            string? response = _port == PressurePort && _baud == 9600 && _stopBits == StopBits.Two
                                && command == "PRESsure? 1"
                ? "0.001,kPa\r\n"
                : null;
            return Task.FromResult(response);
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }

        private static byte[] BuildIoResponse(byte slave, byte coils)
            => Crc16Helper.AppendModbusCrc(new[] { slave, (byte)0x01, (byte)0x01, coils });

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

        private static byte[] BuildElectricResponse(byte slave, float v, float c, float p, float pf)
        {
            var data = new byte[20];
            WriteBigEndianFloat(data, 0, v);
            WriteBigEndianFloat(data, 4, c);
            WriteBigEndianFloat(data, 8, p);
            WriteBigEndianFloat(data, 12, pf);
            return Crc16Helper.AppendModbusCrc(new[] { slave, (byte)0x03, (byte)20 }.Concat(data).ToArray());
        }

        private static void WriteBigEndianFloat(byte[] dest, int offset, float value)
        {
            var bytes = BitConverter.GetBytes(value);
            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
            bytes.CopyTo(dest, offset);
        }
    }
}
