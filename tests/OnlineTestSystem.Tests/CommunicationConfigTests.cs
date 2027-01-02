using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Configuration;
using OnlineTestSystem.Hardware.Probes;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

public class CommunicationConfigTests
{
    [Fact]
    public void RepositoryConfig_MatchesBenchMapping_AndRequiresAllDevices()
    {
        var config = CommunicationConfigLoader.Load(FindRepositoryConfigPath());

        Assert.True(config.TryGet(DeviceKind.Io, out var io));
        Assert.Equal("COM2", io.Port);
        Assert.Equal(9600, io.BaudRate);
        Assert.Equal((byte)1, io.SlaveAddress);
        Assert.Equal(System.IO.Ports.StopBits.One, io.ToParams(DeviceKind.Io).StopBits);

        Assert.True(config.TryGet(DeviceKind.Electric, out var electric));
        Assert.Equal("COM2", electric.Port);
        Assert.Equal(9600, electric.BaudRate);
        Assert.Equal((byte)2, electric.SlaveAddress);

        Assert.True(config.TryGet(DeviceKind.Pressure, out var pressure));
        Assert.Equal("COM6", pressure.Port);
        Assert.Equal(System.IO.Ports.StopBits.Two, pressure.ToParams(DeviceKind.Pressure).StopBits);

        Assert.True(config.TryGet(DeviceKind.TempHumi, out var tempHumi));
        Assert.True(tempHumi.Enabled);
        Assert.Equal("COM4", tempHumi.Port);

        Assert.True(config.TryGet(DeviceKind.PowerSupply, out var powerSupply));
        Assert.True(powerSupply.Enabled);
        Assert.Equal("COM5", powerSupply.Port);
        Assert.Equal(PowerSupplyProtocol.ModbusRtu, powerSupply.ResolveProtocol());

        Assert.True(config.TryGet(DeviceKind.AcPowerSource, out var acPowerSource));
        Assert.True(acPowerSource.Enabled);
        Assert.Equal("COM3", acPowerSource.Port);
        Assert.Equal(9600, acPowerSource.BaudRate);
    }

    [Fact]
    public void Synchronizer_AppliesCommunicationFields_AndLeavesUnrelatedSettingsUntouched()
    {
        var config = CommunicationConfigLoader.Load(FindRepositoryConfigPath());
        var settings = new AppRuntimeSettings
        {
            Com4I4D = "COM1",
            ComZWD415 = "COM1",
            Com218A = "COM3",
            ComDwsp = "COM4",
            ComPowerSupply = "COM5",
            ComAcPowerSource = "COM6",
            PowerSupplyProtocol = PowerSupplyProtocol.Scpi,
            LabelPrinterName = "Zebra",
            Language = "en-US",
            UseMockHardware = false
        };

        Assert.True(CommunicationConfigSynchronizer.Apply(settings, config, out var changes));
        Assert.NotEmpty(changes);
        Assert.Equal("COM2", settings.Com4I4D);
        Assert.Equal("COM2", settings.ComZWD415);
        Assert.Equal("COM6", settings.Com218A);
        Assert.Equal("COM3", settings.ComAcPowerSource);
        Assert.Equal("COM4", settings.ComDwsp);
        Assert.Equal(PowerSupplyProtocol.ModbusRtu, settings.PowerSupplyProtocol);

        // 仅同步通信参数，不碰标签、语言、Mock 等其它运行设置
        Assert.Equal("Zebra", settings.LabelPrinterName);
        Assert.Equal("en-US", settings.Language);
        Assert.False(settings.UseMockHardware);

        Assert.False(CommunicationConfigSynchronizer.Apply(settings, config, out var again));
        Assert.Empty(again);
    }

    [Fact]
    public void Loader_RejectsInvalidOrDuplicateDeviceDefinitions()
    {
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"UNKNOWN":{"port":"COM1"}}}"""));
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"4I4D":{"port":"COM1"},"Io":{"port":"COM2"}}}"""));
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"PSU":{"port":"COM5","stopBits":"Three"}}}"""));
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"PSU":{"port":"USB1"}}}"""));
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"PSU":{"enabled":true,"port":""}}}"""));
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"4I4D":{"enabled":false,"port":"COM2"}}}"""));
        // 两路电源为常驻必选设备，禁止在配置中停用
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"PSU":{"enabled":false,"port":"COM5"}}}"""));
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"HEC-1110":{"enabled":false,"port":"COM3"}}}"""));
        // 温湿度/气压传感器同为常驻设备，不允许通过配置停用
        Assert.Throws<InvalidDataException>(() => CommunicationConfigLoader.Parse(
            """{"devices":{"BDSWL":{"enabled":false,"port":"COM4"}}}"""));
    }

    [Fact]
    public void SerialPortSharing_AllowsCompatibleModbusSlaves_AndRejectsOtherCombinations()
    {
        var io = new SerialConnectionParams("COM2", 9600, StopBits: StopBits.One, SlaveAddress: 1);
        var electric = new SerialConnectionParams("COM2", 9600, StopBits: StopBits.One, SlaveAddress: 2);
        var tempHumi = new SerialConnectionParams("COM2", 9600, StopBits: StopBits.One, SlaveAddress: 1);
        var pressure = new SerialConnectionParams("COM2", 9600, StopBits: StopBits.Two);
        var psuRtu = new SerialConnectionParams("COM2", 9600, StopBits: StopBits.One, SlaveAddress: 3);
        var psuScpi = new SerialConnectionParams(
            "COM2", 9600, StopBits: StopBits.One, SlaveAddress: 3, Protocol: PowerSupplyProtocol.Scpi);

        Assert.True(SerialPortSharing.CanShare(DeviceKind.Io, io, DeviceKind.Electric, electric));
        Assert.True(SerialPortSharing.CanShare(DeviceKind.Electric, electric, DeviceKind.Io, io));
        // 同一从站地址不能共用；线路参数不一致不能共用；非 Modbus/SCPI 设备不能共用
        Assert.False(SerialPortSharing.CanShare(DeviceKind.Io, io, DeviceKind.TempHumi, tempHumi));
        Assert.False(SerialPortSharing.CanShare(DeviceKind.Io, io, DeviceKind.Pressure, pressure));
        Assert.False(SerialPortSharing.CanShare(DeviceKind.Io, io, DeviceKind.Electric, electric with { BaudRate = 38400 }));
        Assert.False(SerialPortSharing.CanShare(DeviceKind.Io, io, DeviceKind.PowerSupply, psuScpi));
        Assert.True(SerialPortSharing.CanShare(DeviceKind.Io, io, DeviceKind.PowerSupply, psuRtu));
    }

    [Fact]
    public async Task HardwareManager_AllowsCompatibleSharedPort_ButRejectsConflict()
    {
        string sharedConfigJson = """
        {
          "devices": {
            "4I4D":    { "port": "COM250", "baudRate": 9600, "stopBits": "One", "slaveAddress": 1 },
            "ZWD415":  { "port": "COM250", "baudRate": 9600, "stopBits": "One", "slaveAddress": 2 },
            "218A":    { "port": "COM251", "baudRate": 9600, "stopBits": "Two" },
            "PSU":     { "port": "COM252", "baudRate": 9600, "stopBits": "One", "slaveAddress": 1, "protocol": "ModbusRtu" },
            "PA63000": { "port": "COM253", "baudRate": 9600, "stopBits": "One", "slaveAddress": 1 }
          }
        }
        """;
        var config = CommunicationConfigLoader.Parse(sharedConfigJson);
        await using var hw = new HardwareManager(new SerialDeviceDetector(
            () => Array.Empty<string>(),
            () => new OfflineProbeChannel()))
        {
            CommunicationConfig = config
        };

        Assert.Equal(9600, hw.ResolveConnectionParams(DeviceKind.Io, "COM250").BaudRate);
        Assert.Equal((byte)2, hw.ResolveConnectionParams(DeviceKind.Electric, "COM250").SlaveAddress);

        var settings = new AppRuntimeSettings
        {
            UseMockHardware = false,
            Com4I4D = "COM250",
            ComZWD415 = "COM250",
            Com218A = "COM251",
            ComPowerSupply = "COM252",
            ComAcPowerSource = "COM253"
        };
        var errors = await hw.ApplySettingsAsync(settings, 220);

        Assert.DoesNotContain(errors, e => e.Contains("Duplicate port", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.StartsWith("IO板卡(COM250)"));
        Assert.Contains(errors, e => e.StartsWith("ZWD415(COM250)"));

        // 218A 与 4I4D 不兼容共口：必须报端口重复，且不进入连接队列
        settings.Com218A = "COM250";
        var conflictErrors = await hw.ApplySettingsAsync(settings, 220);
        Assert.Contains(conflictErrors, e => e.Contains("218A(COM250)") && e.Contains("Duplicate port"));
    }

    private static string FindRepositoryConfigPath()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "config", "communication.json");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        throw new FileNotFoundException("config/communication.json was not found from the test output directory.");
    }

    private sealed class OfflineProbeChannel : ISerialProbeChannel
    {
        public bool IsOpen => false;

        public Task OpenAsync(
            string portName, int baudRate, Parity parity, int dataBits, StopBits stopBits,
            CancellationToken ct = default)
            => Task.CompletedTask;

        public Task CloseAsync() => Task.CompletedTask;

        public Task<byte[]?> ProbeBytesAsync(
            byte[] request, int minBytes, int timeoutMs, CancellationToken ct = default)
            => Task.FromResult<byte[]?>(null);

        public Task<string?> ProbeLineAsync(string command, int timeoutMs, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
