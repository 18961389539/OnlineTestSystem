using System.IO.Ports;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Drivers;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// DX6200 直流电源完整通信库测试：Modbus RTU 寄存器（FC03/04/10）与 SCPI 指令两套协议。
/// </summary>
public class DcPowerSupplyLibraryTests
{
    private static async Task<(DcPowerSupply Supply, FakeChannel Channel)> ConnectAsync(
        PowerSupplyProtocol protocol, params byte[]?[] byteResponses)
    {
        var channel = new FakeChannel().EnqueueBytes(byteResponses);
        var supply = new DcPowerSupply(channel)
        {
            Protocol = protocol,
            VoltageDecimals = 2,
            CurrentDecimals = 1
        };
        await supply.ConnectAsync("COM5");
        channel.ByteRequests.Clear();
        channel.Commands.Clear();
        return (supply, channel);
    }

    private static byte[] ReadFrame(byte slave, byte functionCode, params ushort[] registers)
    {
        var payload = new byte[3 + registers.Length * 2];
        payload[0] = slave;
        payload[1] = functionCode;
        payload[2] = (byte)(registers.Length * 2);
        for (int i = 0; i < registers.Length; i++)
        {
            payload[3 + i * 2] = (byte)(registers[i] >> 8);
            payload[4 + i * 2] = (byte)(registers[i] & 0xFF);
        }
        return Crc16Helper.AppendModbusCrc(payload);
    }

    private static byte[] WriteEcho(byte slave, ushort address, int count)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave, 0x10,
            (byte)(address >> 8), (byte)(address & 0xFF),
            (byte)(count >> 8), (byte)(count & 0xFF)
        });

    private static byte[] ReadRequest(byte slave, byte functionCode, ushort address, ushort count)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave, functionCode,
            (byte)(address >> 8), (byte)(address & 0xFF),
            (byte)(count >> 8), (byte)(count & 0xFF)
        });

    [Fact]
    public async Task Rtu_ReadSetpointsAsync_Reads2001_2003_2005_AndStatusBit0()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu,
            ReadFrame(1, 0x03, 3800, 256),   // 2001/2002：38.00 V / 25.6 A
            ReadFrame(1, 0x03, 5000),        // 2003：50.00 V
            ReadFrame(1, 0x03, 3000),        // 2005：300.0 A
            ReadFrame(1, 0x04, 0x0001));     // 1007：输出开启
        await using var _ = supply;

        DcPowerSupplySetpoints? setpoints = await supply.ReadSetpointsAsync();

        Assert.NotNull(setpoints);
        Assert.Equal(38.00, setpoints!.ReferenceVoltage, 2);
        Assert.Equal(25.6, setpoints.ReferenceCurrent, 1);
        Assert.Equal(50.00, setpoints.OverVoltage, 2);
        Assert.Equal(300.0, setpoints.OverCurrent, 1);
        Assert.True(setpoints.OutputOn);

        Assert.Equal(ReadRequest(1, 0x03, 2001, 2), channel.ByteRequests[0]);
        Assert.Equal(ReadRequest(1, 0x03, 2003, 1), channel.ByteRequests[1]);
        Assert.Equal(ReadRequest(1, 0x03, 2005, 1), channel.ByteRequests[2]);
        Assert.Equal(ReadRequest(1, 0x04, 1007, 1), channel.ByteRequests[3]);
    }

    [Fact]
    public async Task Rtu_ReadOperatingModeAsync_FallsBackToFc04AndDecodesBits()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu,
            null,                            // FC03 无应答 → 回退 FC04
            ReadFrame(1, 0x04, 0x3C05));     // 位0 OVP | 位2 OCP | 位10 低量程 | 位11 蜂鸣 | 位12-13=3
        await using var _ = supply;

        DcPowerSupplyOperatingMode? mode = await supply.ReadOperatingModeAsync();

        Assert.NotNull(mode);
        Assert.True(mode!.OverVoltageProtectionEnabled);
        Assert.True(mode.OverCurrentProtectionEnabled);
        Assert.True(mode.LowRange);
        Assert.True(mode.BuzzerEnabled);
        Assert.Equal(3, mode.PowerOnOutputMode);
        Assert.Equal(0x3C05, mode.ToRaw());

        Assert.Equal(ReadRequest(1, 0x03, 2014, 1), channel.ByteRequests[0]);
        Assert.Equal(ReadRequest(1, 0x04, 2014, 1), channel.ByteRequests[1]);
    }

    [Fact]
    public async Task Rtu_SetOperatingModeAsync_WritesRegister2014()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu, WriteEcho(1, 2014, 1));
        await using var _ = supply;

        bool ok = await supply.SetOperatingModeAsync(
            new DcPowerSupplyOperatingMode(true, true, false, false, 0));

        Assert.True(ok);
        byte[] expected = Crc16Helper.AppendModbusCrc(new byte[]
        {
            1, 0x10, 0x07, 0xDE, 0x00, 0x01, 0x02, 0x00, 0x05
        });
        Assert.Equal(expected, channel.ByteRequests.Single());
    }

    [Fact]
    public async Task Rtu_ReadDeviceStatusAsync_DecodesExternalControlBit()
    {
        var (supply, _) = await ConnectAsync(PowerSupplyProtocol.ModbusRtu, ReadFrame(1, 0x04, 0x0009));
        await using var __ = supply;

        DcPowerSupplyDeviceStatus? status = await supply.ReadDeviceStatusAsync();

        Assert.NotNull(status);
        Assert.Equal(0x0009, status!.Raw);
        Assert.True(status.IsOutputOn);
        Assert.True(status.IsExternalControl);
        Assert.False(status.IsConstantCurrent);
        Assert.False(status.IsFault);
    }

    [Fact]
    public async Task Rtu_ReadRegulationModeAsync_UsesStatusBits()
    {
        var (ccSupply, _) = await ConnectAsync(PowerSupplyProtocol.ModbusRtu, ReadFrame(1, 0x04, 0x0002));
        await using var _ = ccSupply;
        Assert.Equal(DcPowerSupplyRegulationMode.ConstantCurrent, await ccSupply.ReadRegulationModeAsync());

        var (cvSupply, __) = await ConnectAsync(PowerSupplyProtocol.ModbusRtu, ReadFrame(1, 0x04, 0x0004));
        await using var ___ = cvSupply;
        Assert.Equal(DcPowerSupplyRegulationMode.ConstantVoltage, await cvSupply.ReadRegulationModeAsync());

        var (idleSupply, ____) = await ConnectAsync(PowerSupplyProtocol.ModbusRtu, ReadFrame(1, 0x04, 0x0000));
        await using var _____ = idleSupply;
        Assert.Null(await idleSupply.ReadRegulationModeAsync());
    }

    [Fact]
    public async Task Scpi_ReadSetpointsAsync_QueriesVoltCurrProtectionAndOutput()
    {
        var (supply, channel) = await ConnectAsync(PowerSupplyProtocol.Scpi);
        await using var _ = supply;
        channel.EnqueueLines("12.50", "2.5", "15.0", "3.0", "1");

        DcPowerSupplySetpoints? setpoints = await supply.ReadSetpointsAsync();

        Assert.NotNull(setpoints);
        Assert.Equal(12.5, setpoints!.ReferenceVoltage, 2);
        Assert.Equal(2.5, setpoints.ReferenceCurrent, 2);
        Assert.Equal(15.0, setpoints.OverVoltage, 2);
        Assert.Equal(3.0, setpoints.OverCurrent, 2);
        Assert.True(setpoints.OutputOn);
        Assert.Equal(new[] { "VOLT?", "CURR?", "VOLT:PROT?", "CURR:PROT?", "OUTP?" }, channel.Commands);
    }

    [Fact]
    public async Task Scpi_ReadRegulationModeAsync_ParsesCvAndCc()
    {
        var (supply, channel) = await ConnectAsync(PowerSupplyProtocol.Scpi);
        await using var _ = supply;
        channel.EnqueueLines("CV", "CC");

        Assert.Equal(DcPowerSupplyRegulationMode.ConstantVoltage, await supply.ReadRegulationModeAsync());
        Assert.Equal(DcPowerSupplyRegulationMode.ConstantCurrent, await supply.ReadRegulationModeAsync());
        Assert.Equal(new[] { "MEAS:OUTP:COND?", "MEAS:OUTP:COND?" }, channel.Commands);
    }

    [Fact]
    public async Task Scpi_SetOverVoltageAndCurrent_UseProtectionCommandsWithReadback()
    {
        var (supply, channel) = await ConnectAsync(PowerSupplyProtocol.Scpi);
        await using var _ = supply;
        channel.EnqueueLines(null, "15.0", null, "3.0");

        Assert.True(await supply.SetOverVoltageAsync(15));
        Assert.True(await supply.SetOverCurrentAsync(3));
        Assert.Equal(
            new[] { "VOLT:PROT 15", "VOLT:PROT?", "CURR:PROT 3", "CURR:PROT?" },
            channel.Commands);
    }

    [Fact]
    public async Task Rtu_SetOverVoltageAndCurrent_Write2003And2005()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu, WriteEcho(1, 2003, 1), WriteEcho(1, 2005, 1));
        await using var _ = supply;

        Assert.True(await supply.SetOverVoltageAsync(50.0));
        Assert.True(await supply.SetOverCurrentAsync(300.0));

        byte[] expectedOv = Crc16Helper.AppendModbusCrc(new byte[]
        {
            1, 0x10, 0x07, 0xD3, 0x00, 0x01, 0x02, 0x13, 0x88   // 5000
        });
        byte[] expectedOc = Crc16Helper.AppendModbusCrc(new byte[]
        {
            1, 0x10, 0x07, 0xD5, 0x00, 0x01, 0x02, 0x0B, 0xB8   // 3000
        });
        Assert.Equal(expectedOv, channel.ByteRequests[0]);
        Assert.Equal(expectedOc, channel.ByteRequests[1]);
        Assert.False(await supply.SetOverVoltageAsync(-1));
    }

    [Fact]
    public async Task Rtu_AddressAndBaudRate_ReadWriteAndSyncDriverState()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu,
            ReadFrame(1, 0x03, 3),           // 2000 地址
            WriteEcho(1, 2000, 1),           // 写地址 7
            ReadFrame(7, 0x03, 2),           // 新地址读 2007 波特率代码
            WriteEcho(7, 2007, 1));          // 写波特率代码 4 → 115200
        await using var _ = supply;

        Assert.Equal(3, await supply.ReadDeviceAddressAsync());
        Assert.True(await supply.SetDeviceAddressAsync(7));
        Assert.Equal(7, supply.SlaveAddress);
        Assert.Equal(2, await supply.ReadBaudRateCodeAsync());
        Assert.True(await supply.SetBaudRateCodeAsync(4));
        Assert.Equal(115200, supply.BaudRate);

        Assert.False(await supply.SetDeviceAddressAsync(0));
        Assert.False(await supply.SetDeviceAddressAsync(248));
        Assert.False(await supply.SetBaudRateCodeAsync(5));
        Assert.Equal(4, channel.ByteRequests.Count);
        Assert.Equal(ReadRequest(1, 0x03, 2000, 1), channel.ByteRequests[0]);
        Assert.Equal(ReadRequest(7, 0x03, 2007, 1), channel.ByteRequests[2]);
    }

    [Fact]
    public async Task Rtu_ProtocolRegister_ReadsAndSwitchesDriverMode()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu,
            ReadFrame(1, 0x03, 65),          // 2020 = 65 → SCPI
            WriteEcho(1, 2020, 1));          // 写 2020 = 65
        await using var _ = supply;

        Assert.Equal(DcPowerSupplyProtocolCode.Scpi, await supply.ReadCommunicationProtocolAsync());
        Assert.True(await supply.SetCommunicationProtocolAsync(DcPowerSupplyProtocolCode.Scpi));
        Assert.Equal(PowerSupplyProtocol.Scpi, supply.Protocol);

        // 切到 SCPI 后 RTU 专用功能被拒绝
        Assert.Null(await supply.ReadOperatingModeAsync());
        Assert.Null(await supply.ReadDeviceAddressAsync());
        Assert.False(await supply.SetDeviceAddressAsync(3));
        Assert.Equal(2, channel.ByteRequests.Count);
    }

    [Fact]
    public async Task Rtu_SavedReferences_ReadAndWriteRegisters2021_2022()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu,
            ReadFrame(1, 0x03, 3800, 256),
            WriteEcho(1, 2021, 2));
        await using var _ = supply;

        DcPowerSupplySavedReferences? saved = await supply.ReadPowerDownSavedReferencesAsync();
        Assert.Equal(new DcPowerSupplySavedReferences(38.00, 25.6), saved);
        Assert.Equal(ReadRequest(1, 0x03, 2021, 2), channel.ByteRequests[0]);

        Assert.True(await supply.SetPowerDownSavedReferencesAsync(38.0, 25.6));
        byte[] expected = Crc16Helper.AppendModbusCrc(new byte[]
        {
            1, 0x10, 0x07, 0xE5, 0x00, 0x02, 0x04, 0x0E, 0xD8, 0x01, 0x00
        });
        Assert.Equal(expected, channel.ByteRequests[1]);
    }

    [Fact]
    public async Task GenericRegisterMethods_UseFc03_Fc04_Fc10_AndValidateCounts()
    {
        var (supply, channel) = await ConnectAsync(
            PowerSupplyProtocol.ModbusRtu,
            ReadFrame(1, 0x03, 1, 2),
            ReadFrame(1, 0x04, 10, 20),
            WriteEcho(1, 2001, 2));
        await using var _ = supply;

        Assert.Equal(new ushort[] { 1, 2 }, await supply.ReadHoldingRegistersAsync(2014, 2));
        Assert.Equal(new ushort[] { 10, 20 }, await supply.ReadInputRegistersAsync(1000, 2));
        Assert.True(await supply.WriteRegistersAsync(2001, new ushort[] { 3800, 256 }));

        Assert.Equal(ReadRequest(1, 0x03, 2014, 2), channel.ByteRequests[0]);
        Assert.Equal(ReadRequest(1, 0x04, 1000, 2), channel.ByteRequests[1]);
        Assert.Equal(Crc16Helper.AppendModbusCrc(new byte[]
        {
            1, 0x10, 0x07, 0xD1, 0x00, 0x02, 0x04, 0x0E, 0xD8, 0x01, 0x00
        }), channel.ByteRequests[2]);

        Assert.Null(await supply.ReadHoldingRegistersAsync(2000, 0));
        Assert.Null(await supply.ReadHoldingRegistersAsync(2000, 21));
        Assert.False(await supply.WriteRegistersAsync(2000, Array.Empty<ushort>()));
        Assert.False(await supply.WriteRegistersAsync(2000, new ushort[21]));
        Assert.Equal(3, channel.ByteRequests.Count);
    }

    [Fact]
    public void BaudRateHelper_MapsCodesToRates()
    {
        Assert.True(DcPowerSupplyBaudRates.TryGetBaudRate(0, out int b9600));
        Assert.Equal(9600, b9600);
        Assert.True(DcPowerSupplyBaudRates.TryGetBaudRate(4, out int b115200));
        Assert.Equal(115200, b115200);
        Assert.False(DcPowerSupplyBaudRates.TryGetBaudRate(5, out _));
        Assert.True(DcPowerSupplyBaudRates.TryGetCode(38400, out int code));
        Assert.Equal(2, code);
        Assert.False(DcPowerSupplyBaudRates.TryGetCode(12345, out _));
    }

    private sealed class FakeChannel : ISerialChannel
    {
        private readonly Queue<byte[]?> _byteResponses = new();
        private readonly Queue<string?> _lineResponses = new();

        public bool IsOpen { get; private set; }
        public string PortName { get; private set; } = "FAKE";
        public List<byte[]> ByteRequests { get; } = new();
        public List<string> Commands { get; } = new();

        public event Action<string>? RawFrameLogged;

        public FakeChannel EnqueueBytes(params byte[]?[] responses)
        {
            foreach (byte[]? response in responses) _byteResponses.Enqueue(response);
            return this;
        }

        public FakeChannel EnqueueLines(params string?[] responses)
        {
            foreach (string? response in responses) _lineResponses.Enqueue(response);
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
            RawFrameLogged?.Invoke($"TX[{PortName}]: {Crc16Helper.BytesToHex(request)}");
            return Task.FromResult(_byteResponses.Count > 0 ? _byteResponses.Dequeue() : null);
        }

        public Task<string?> SendAndReadLineAsync(string command, int timeoutMs = 400, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Commands.Add(command);
            return Task.FromResult(_lineResponses.Count > 0 ? _lineResponses.Dequeue() : null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
