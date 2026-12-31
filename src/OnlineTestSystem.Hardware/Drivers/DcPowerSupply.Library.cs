using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Hardware.Drivers;

// DX6200 系列数控直流电源完整通信库（《User Manual of DX6200 Series Power Supply》）。
// 寄存器：1000 输出电压 / 1001 输出电流 / 1007 设备状态（只读输入寄存器，FC04）；
// 2000 设备地址 / 2001 基准电压 / 2002 基准电流 / 2003 过压值 / 2005 过流值 / 2007 波特率 /
// 2014 工作模式 / 2016 输出控制 / 2020 协议类型 / 2021-2022 掉电保存基准（配置区，FC03 读 / FC10 写）。
public sealed partial class DcPowerSupply
{
    public const ushort RegDeviceAddress = 2000;
    public const ushort RegBaudRate = 2007;
    public const ushort RegOperatingMode = 2014;
    public const ushort RegCommunicationProtocol = 2020;
    public const ushort RegSaveVoltage = 2021;
    public const ushort RegSaveCurrent = 2022;

    private const int MaxRegisterBlockCount = 20;

    // ── 两种协议通用 ──

    /// <summary>读设定值汇总：SCPI 读 VOLT?/CURR?/VOLT:PROT?/CURR:PROT?/OUTP?；RTU 读 2001/2002/2003/2005 + 1007 位 0。</summary>
    public async Task<DcPowerSupplySetpoints?> ReadSetpointsAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return null;

        if (Protocol == PowerSupplyProtocol.Scpi)
        {
            double? voltage = ParseScpiNumber(await _channel.SendAndReadLineAsync("VOLT?", 400, ct));
            if (voltage is not double v || !IsPlausibleSetpoint(v)) return null;

            double? current = ParseScpiNumber(await _channel.SendAndReadLineAsync("CURR?", 400, ct));
            if (current is not double c || !IsPlausibleSetpoint(c)) return null;

            double? overVoltage = ParseScpiNumber(await _channel.SendAndReadLineAsync("VOLT:PROT?", 400, ct));
            if (overVoltage is not double ov || !IsPlausibleSetpoint(ov)) return null;

            double? overCurrent = ParseScpiNumber(await _channel.SendAndReadLineAsync("CURR:PROT?", 400, ct));
            if (overCurrent is not double oc || !IsPlausibleSetpoint(oc)) return null;

            bool? outputOn = ParseScpiBool(await _channel.SendAndReadLineAsync("OUTP?", 400, ct));
            if (outputOn == null) return null;

            return new DcPowerSupplySetpoints(v, c, ov, oc, outputOn.Value);
        }

        ushort[]? voltageCurrent = await ReadConfigRegistersAsync(RegSetVoltage, 2, ct);
        if (voltageCurrent == null) return null;
        ushort[]? overVoltageReg = await ReadConfigRegistersAsync(RegOverVoltage, 1, ct);
        if (overVoltageReg == null) return null;
        ushort[]? overCurrentReg = await ReadConfigRegistersAsync(RegOverCurrent, 1, ct);
        if (overCurrentReg == null) return null;
        ushort? status = await ReadDeviceStatusRawAsync(ct);
        if (status == null) return null;

        return new DcPowerSupplySetpoints(
            RawToValue(voltageCurrent[0], VoltageDecimals),
            RawToValue(voltageCurrent[1], CurrentDecimals),
            RawToValue(overVoltageReg[0], VoltageDecimals),
            RawToValue(overCurrentReg[0], CurrentDecimals),
            (status.Value & 0x0001) != 0);
    }

    /// <summary>读当前调节模式：SCPI 用 MEAS:OUTP:COND?（CV|CC），RTU 用 1007 位 1（CC）/位 2（CV）。</summary>
    public async Task<DcPowerSupplyRegulationMode?> ReadRegulationModeAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return null;

        if (Protocol == PowerSupplyProtocol.Scpi)
        {
            string? line = FirstLine(await _channel.SendAndReadLineAsync("MEAS:OUTP:COND?", 400, ct))?.ToUpperInvariant();
            if (string.IsNullOrEmpty(line)) return null;
            if (line.Contains("CC", StringComparison.Ordinal)) return DcPowerSupplyRegulationMode.ConstantCurrent;
            if (line.Contains("CV", StringComparison.Ordinal)) return DcPowerSupplyRegulationMode.ConstantVoltage;
            return null;
        }

        ushort? status = await ReadDeviceStatusRawAsync(ct);
        if (status == null) return null;
        if ((status.Value & 0x0002) != 0) return DcPowerSupplyRegulationMode.ConstantCurrent;
        if ((status.Value & 0x0004) != 0) return DcPowerSupplyRegulationMode.ConstantVoltage;
        return null;
    }

    /// <summary>单独设置过压保护值（SCPI: VOLT:PROT；RTU: 2003）。</summary>
    public async Task<bool> SetOverVoltageAsync(double overVoltage, CancellationToken ct = default)
    {
        if (!IsPlausibleSetpoint(overVoltage)) return false;
        if (Protocol == PowerSupplyProtocol.Scpi)
            return await SetScpiValueAsync("VOLT:PROT", "VOLT:PROT?", overVoltage, ScpiTolerance(VoltageDecimals), ct);
        if (!TryValueToRaw(overVoltage, VoltageDecimals, out ushort raw)) return false;
        return await WriteRegisterBlockAsync(RegOverVoltage, ct, raw).ConfigureAwait(false);
    }

    /// <summary>单独设置过流保护值（SCPI: CURR:PROT；RTU: 2005）。</summary>
    public async Task<bool> SetOverCurrentAsync(double overCurrent, CancellationToken ct = default)
    {
        if (!IsPlausibleSetpoint(overCurrent)) return false;
        if (Protocol == PowerSupplyProtocol.Scpi)
            return await SetScpiValueAsync("CURR:PROT", "CURR:PROT?", overCurrent, ScpiTolerance(CurrentDecimals), ct);
        if (!TryValueToRaw(overCurrent, CurrentDecimals, out ushort raw)) return false;
        return await WriteRegisterBlockAsync(RegOverCurrent, ct, raw).ConfigureAwait(false);
    }

    // ── Modbus RTU 状态/配置寄存器 ──

    /// <summary>读 1007 设备状态原始值（FC04）；SCPI 模式没有对应原始寄存器，返回 null。</summary>
    public async Task<ushort?> ReadDeviceStatusRawAsync(CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return null;
        ushort[]? registers = await ReadInputRegistersAsync(RegDeviceStatus, 1, ct).ConfigureAwait(false);
        return registers?[0];
    }

    /// <summary>读 1007 设备状态并完整解码（含位 3 外部控制）。</summary>
    public async Task<DcPowerSupplyDeviceStatus?> ReadDeviceStatusAsync(CancellationToken ct = default)
        => await ReadDeviceStatusRawAsync(ct).ConfigureAwait(false) is { } raw
            ? DcPowerSupplyDeviceStatus.Decode(raw)
            : null;

    /// <summary>读 2014 工作模式；SCPI 模式返回 null。</summary>
    public async Task<DcPowerSupplyOperatingMode?> ReadOperatingModeAsync(CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return null;
        ushort[]? registers = await ReadConfigRegistersAsync(RegOperatingMode, 1, ct).ConfigureAwait(false);
        return registers == null ? null : DcPowerSupplyOperatingMode.Decode(registers[0]);
    }

    /// <summary>写 2014 工作模式；SCPI 模式不支持返回 false。</summary>
    public async Task<bool> SetOperatingModeAsync(DcPowerSupplyOperatingMode mode, CancellationToken ct = default)
    {
        if (mode == null || Protocol == PowerSupplyProtocol.Scpi) return false;
        return await WriteRegisterBlockAsync(RegOperatingMode, ct, mode.ToRaw()).ConfigureAwait(false);
    }

    /// <summary>读 2000 设备地址；SCPI 模式返回 null。</summary>
    public async Task<int?> ReadDeviceAddressAsync(CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return null;
        ushort[]? registers = await ReadConfigRegistersAsync(RegDeviceAddress, 1, ct).ConfigureAwait(false);
        return registers?[0];
    }

    /// <summary>写 2000 设备地址（1~247）；成功后同步 <see cref="SlaveAddress"/>。</summary>
    public async Task<bool> SetDeviceAddressAsync(byte address, CancellationToken ct = default)
    {
        if (address is < 1 or > 247 || Protocol == PowerSupplyProtocol.Scpi) return false;
        bool ok = await WriteRegisterBlockAsync(RegDeviceAddress, ct, address).ConfigureAwait(false);
        if (ok) SlaveAddress = address;
        return ok;
    }

    /// <summary>读 2007 波特率代码（0~4 → 9600/19200/38400/57600/115200）；SCPI 模式返回 null。</summary>
    public async Task<int?> ReadBaudRateCodeAsync(CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return null;
        ushort[]? registers = await ReadConfigRegistersAsync(RegBaudRate, 1, ct).ConfigureAwait(false);
        return registers?[0];
    }

    /// <summary>写 2007 波特率代码（0~4）；成功后同步 <see cref="BaudRate"/>，重新连接后生效。</summary>
    public async Task<bool> SetBaudRateCodeAsync(int code, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi || !DcPowerSupplyBaudRates.TryGetBaudRate(code, out int baudRate))
            return false;
        bool ok = await WriteRegisterBlockAsync(RegBaudRate, ct, (ushort)code).ConfigureAwait(false);
        if (ok) BaudRate = baudRate;
        return ok;
    }

    /// <summary>读 2020 协议类型（0 → ModbusRtu，65 → Scpi）；SCPI 模式返回 null。</summary>
    public async Task<DcPowerSupplyProtocolCode?> ReadCommunicationProtocolAsync(CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return null;
        ushort[]? registers = await ReadConfigRegistersAsync(RegCommunicationProtocol, 1, ct).ConfigureAwait(false);
        if (registers == null) return null;
        return registers[0] switch
        {
            0 => DcPowerSupplyProtocolCode.ModbusRtu,
            65 => DcPowerSupplyProtocolCode.Scpi,
            _ => null
        };
    }

    /// <summary>写 2020 协议类型；成功后同步驱动 <see cref="Protocol"/> 模式，仪表需按新协议重新通信。</summary>
    public async Task<bool> SetCommunicationProtocolAsync(
        DcPowerSupplyProtocolCode protocol, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(protocol) || Protocol == PowerSupplyProtocol.Scpi) return false;
        bool ok = await WriteRegisterBlockAsync(
            RegCommunicationProtocol, ct, (ushort)(int)protocol).ConfigureAwait(false);
        if (ok)
            Protocol = protocol == DcPowerSupplyProtocolCode.Scpi
                ? PowerSupplyProtocol.Scpi
                : PowerSupplyProtocol.ModbusRtu;
        return ok;
    }

    /// <summary>读 2021/2022 掉电保存的电压/电流基准；SCPI 模式返回 null。</summary>
    public async Task<DcPowerSupplySavedReferences?> ReadPowerDownSavedReferencesAsync(CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return null;
        ushort[]? registers = await ReadConfigRegistersAsync(RegSaveVoltage, 2, ct).ConfigureAwait(false);
        if (registers == null) return null;
        return new DcPowerSupplySavedReferences(
            RawToValue(registers[0], VoltageDecimals),
            RawToValue(registers[1], CurrentDecimals));
    }

    /// <summary>写 2021/2022 掉电保存的电压/电流基准；SCPI 模式不支持返回 false。</summary>
    public async Task<bool> SetPowerDownSavedReferencesAsync(
        double voltage, double current, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi) return false;
        if (!TryValueToRaw(voltage, VoltageDecimals, out ushort vRaw)
            || !TryValueToRaw(current, CurrentDecimals, out ushort cRaw))
            return false;
        return await WriteRegisterBlockAsync(RegSaveVoltage, ct, vRaw, cRaw).ConfigureAwait(false);
    }

    // ── 通用 Modbus 寄存器读写 ──

    /// <summary>FC10 写多个寄存器（1~20 个）；返回 FC10 标准应答是否与请求一致。</summary>
    public Task<bool> WriteRegistersAsync(ushort address, ushort[] values, CancellationToken ct = default)
    {
        if (values == null || values.Length is < 1 or > MaxRegisterBlockCount)
            return Task.FromResult(false);
        return WriteRegisterBlockAsync(address, ct, values);
    }

    /// <summary>按功能码（0x03 保持 / 0x04 输入）读寄存器，count 1~20。</summary>
    private async Task<ushort[]?> ReadRegistersByFunctionAsync(
        byte functionCode, ushort address, ushort count, CancellationToken ct)
    {
        if (!IsConnected || count is < 1 or > MaxRegisterBlockCount) return null;

        byte[] request = BuildReadRequest(SlaveAddress, functionCode, address, count);
        int expectedMin = 3 + count * 2 + 2;
        byte[]? resp = await _channel.SendAndReceiveBytesAsync(
            request,
            expectedMin,
            60,
            500,
            ct,
            (header, length) => PeekReadResponseLength(header, length, SlaveAddress, count, functionCode)).ConfigureAwait(false);

        return TryParseReadResponse(resp, SlaveAddress, count, out ushort[] registers, functionCode)
            ? registers
            : null;
    }

    /// <summary>配置区读取：优先 FC03 保持寄存器，失败再尝试 FC04 输入寄存器（手册未逐地址标注寄存器类别）。</summary>
    private async Task<ushort[]?> ReadConfigRegistersAsync(ushort address, ushort count, CancellationToken ct)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(address, count, ct).ConfigureAwait(false);
        if (registers != null) return registers;
        return await ReadInputRegistersAsync(address, count, ct).ConfigureAwait(false);
    }

    /// <summary>构造 FC03/FC04 读寄存器请求；默认功能码 0x04 与旧 <see cref="BuildReadRequest(byte, ushort, ushort)"/> 一致。</summary>
    public static byte[] BuildReadRequest(byte slave, byte functionCode, ushort address, ushort count)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            functionCode,
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            (byte)(count >> 8),
            (byte)(count & 0xFF)
        });

    private static bool IsPlausibleSetpoint(double value)
        => double.IsFinite(value) && value >= 0 && value <= 1_000_000;
}
