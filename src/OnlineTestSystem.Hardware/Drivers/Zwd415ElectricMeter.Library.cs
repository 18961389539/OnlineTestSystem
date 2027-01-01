using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Hardware.Drivers;

// 青智 ZWD414B / ZWD415 / ZWD416 单相变送器完整 Modbus-RTU 寄存器库
// 依据《ZWD414B-ZWD415-ZWD416 寄存器地址 V1.03》与《综合电量变送器使用说明书 V4.1》：
// · 浮点数均为 IEEE-754 大端 4 字节（高字在前、高字节在前），占 2 个连续寄存器；
// · 读用功能码 0x03，写用功能码 0x10（手册 16H/10H）；
// · 0x1F51/0x1F52/0x1F80/0x1F82 等配置寄存器改动会影响后续通信，写入成功后调用方需同步 SlaveAddress/串口参数。
public sealed partial class Zwd415ElectricMeter
{
    public const byte FunctionReadHoldingRegisters = 0x03;
    public const byte FunctionWriteMultipleRegisters = 0x10;

    // 基本数据单元（读）
    public const ushort RegVoltage = 0x1000;
    public const ushort RegCurrent = 0x1002;
    public const ushort RegActivePower = 0x1004;
    public const ushort RegPowerFactor = 0x1006;
    public const ushort RegFrequency = 0x1008;
    public const ushort RegReactivePower = 0x100A;
    public const ushort RegActiveEnergy = 0x100E;
    public const ushort RegAccumulatedTime = 0x1010;
    /// <summary>0x1030 起连续 12 个寄存器：电压 AC/DC/RMS、电流 AC/DC/RMS（ZWD415/416 V1.90+）。</summary>
    public const ushort RegWaveformComponentsStart = 0x1030;

    // 配置寄存器
    public const ushort RegAlarmHigh = 0x1900;
    public const ushort RegAlarmLow = 0x1902;
    public const ushort RegAnalogOutputHigh = 0x1A00;
    public const ushort RegAnalogOutputLow = 0x1A02;
    public const ushort RegVoltageRatio = 0x1F00;
    public const ushort RegCurrentRatio = 0x1F02;
    public const ushort RegCommunicationAddress = 0x1F51;
    public const ushort RegBaudRate = 0x1F52;
    public const ushort RegZeroAlarmEnabled = 0x1F53;
    public const ushort RegEnergyCommand = 0x1F55;
    public const ushort RegAlarmDelay = 0x1F56;
    public const ushort RegMeasurementMode = 0x1F60;
    public const ushort RegAlarmObject = 0x1F80;
    public const ushort RegAnalogOutputObject = 0x1F82;

    /// <summary>波特率寄存器代码 0~7 对应波特率（青智通用 Modbus 规约说明 D）。</summary>
    public static readonly IReadOnlyList<int> BaudRates = new[] { 300, 600, 1200, 2400, 4800, 9600, 19200, 38400 };

    private const int MaxReadRegisterCount = 125;
    private const int MaxWriteRegisterCount = 20;

    // ── 测量数据 ──

    /// <summary>读一次完整测量：基本 + 附加 + 可选交直流分量（旧固件不支持分量时为 null）。</summary>
    public async Task<Zwd415Readings?> ReadAllAsync(CancellationToken ct = default)
    {
        Zwd415BasicMeasurement? basic = await ReadBasicAsync(ct).ConfigureAwait(false);
        if (basic == null) return null;
        Zwd415ExtraMeasurement? extra = await ReadExtraAsync(ct).ConfigureAwait(false);
        if (extra == null) return null;
        Zwd415WaveformComponents? waveform = await ReadWaveformComponentsAsync(ct).ConfigureAwait(false);
        return new Zwd415Readings(
            basic.Voltage, basic.Current, basic.ActivePower, basic.PowerFactor, basic.Frequency,
            extra.ReactivePower, extra.ActiveEnergyWh, extra.AccumulatedMinutes, waveform);
    }

    /// <summary>读基本数据单元 0x1000~0x1008（一次 FC03 读 10 个寄存器）。</summary>
    public async Task<Zwd415BasicMeasurement?> ReadBasicAsync(CancellationToken ct = default)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(RegVoltage, 10, ct).ConfigureAwait(false);
        if (registers == null) return null;
        if (!TryDecodeFloat(registers, 0, out double voltage)
            || !TryDecodeFloat(registers, 2, out double current)
            || !TryDecodeFloat(registers, 4, out double activePower)
            || !TryDecodeFloat(registers, 6, out double powerFactor)
            || !TryDecodeFloat(registers, 8, out double frequency))
            return null;
        return new Zwd415BasicMeasurement(voltage, current, activePower, powerFactor, frequency);
    }

    /// <summary>读附加数据单元：无功功率 0x100A、有功电能 0x100E、累计时间 0x1010。</summary>
    public async Task<Zwd415ExtraMeasurement?> ReadExtraAsync(CancellationToken ct = default)
    {
        double? reactive = await ReadFloatAsync(RegReactivePower, ct).ConfigureAwait(false);
        if (reactive == null) return null;

        // 0x100E 有功电能（2 寄存器）与 0x1010 累计时间（2 寄存器）地址连续，一帧读完
        ushort[]? energyAndTime = await ReadHoldingRegistersAsync(RegActiveEnergy, 4, ct).ConfigureAwait(false);
        if (energyAndTime == null
            || !TryDecodeFloat(energyAndTime, 0, out double energy)
            || !TryDecodeFloat(energyAndTime, 2, out double minutes))
            return null;
        return new Zwd415ExtraMeasurement(reactive.Value, energy, minutes);
    }

    /// <summary>读 0x1030~0x103A 交直流分量；旧固件（&lt; V1.90）不支持时返回 null。</summary>
    public async Task<Zwd415WaveformComponents?> ReadWaveformComponentsAsync(CancellationToken ct = default)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(RegWaveformComponentsStart, 12, ct).ConfigureAwait(false);
        if (registers == null) return null;
        if (!TryDecodeFloat(registers, 0, out double voltageAc)
            || !TryDecodeFloat(registers, 2, out double voltageDc)
            || !TryDecodeFloat(registers, 4, out double voltageRms)
            || !TryDecodeFloat(registers, 6, out double currentAc)
            || !TryDecodeFloat(registers, 8, out double currentDc)
            || !TryDecodeFloat(registers, 10, out double currentRms))
            return null;
        return new Zwd415WaveformComponents(voltageAc, voltageDc, voltageRms, currentAc, currentDc, currentRms);
    }

    // ── 配置汇总 ──

    /// <summary>读取全部配置寄存器；任一寄存器读取失败返回 null。</summary>
    public async Task<Zwd415Configuration?> ReadConfigurationAsync(CancellationToken ct = default)
    {
        Zwd415Limits? alarm = await ReadAlarmLimitsAsync(ct).ConfigureAwait(false);
        if (alarm == null) return null;
        // 模拟量输出为选配件；未选配时读 DA 寄存器无应答/异常，不阻断其余配置读取。
        Zwd415Limits? analog = await ReadAnalogOutputLimitsAsync(ct).ConfigureAwait(false);
        Zwd415Ratios? ratios = await ReadRatiosAsync(ct).ConfigureAwait(false);
        if (ratios == null) return null;

        int? address = await ReadCommunicationAddressAsync(ct).ConfigureAwait(false);
        if (address == null) return null;
        int? baud = await ReadBaudRateCodeAsync(ct).ConfigureAwait(false);
        if (baud == null) return null;
        bool? zeroAlarm = await ReadZeroAlarmEnabledAsync(ct).ConfigureAwait(false);
        if (zeroAlarm == null) return null;
        bool? energy = await ReadEnergyAccumulatingAsync(ct).ConfigureAwait(false);
        if (energy == null) return null;
        int? delay = await ReadAlarmDelayAsync(ct).ConfigureAwait(false);
        if (delay == null) return null;
        Zwd415AlarmTarget? alarmObject = await ReadAlarmObjectAsync(ct).ConfigureAwait(false);
        if (alarmObject == null) return null;
        Zwd415AlarmTarget? analogObject = await ReadAnalogOutputObjectAsync(ct).ConfigureAwait(false);
        Zwd415MeasurementMode? mode = await ReadMeasurementModeAsync(ct).ConfigureAwait(false);
        if (mode == null) return null;

        return new Zwd415Configuration(
            alarm, analog, ratios, address.Value, baud.Value, zeroAlarm.Value, energy.Value,
            delay.Value, alarmObject.Value, analogObject, mode.Value);
    }

    // ── 报警上下限 / DA 上下限 ──

    public async Task<Zwd415Limits?> ReadAlarmLimitsAsync(CancellationToken ct = default)
        => await ReadFloatPairAsync(RegAlarmHigh, ct).ConfigureAwait(false) is { } pair
            ? new Zwd415Limits(pair.First, pair.Second)
            : null;

    public Task<bool> SetAlarmLimitsAsync(double high, double low, CancellationToken ct = default)
        => WriteFloatPairAsync(RegAlarmHigh, high, low, ct);

    public async Task<Zwd415Limits?> ReadAnalogOutputLimitsAsync(CancellationToken ct = default)
        => await ReadFloatPairAsync(RegAnalogOutputHigh, ct).ConfigureAwait(false) is { } pair
            ? new Zwd415Limits(pair.First, pair.Second)
            : null;

    public Task<bool> SetAnalogOutputLimitsAsync(double high, double low, CancellationToken ct = default)
        => WriteFloatPairAsync(RegAnalogOutputHigh, high, low, ct);

    // ── 电压/电流倍率 ──

    public async Task<Zwd415Ratios?> ReadRatiosAsync(CancellationToken ct = default)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(RegVoltageRatio, 4, ct).ConfigureAwait(false);
        if (registers == null
            || !TryDecodeFloat(registers, 0, out double voltageRatio)
            || !TryDecodeFloat(registers, 2, out double currentRatio))
            return null;
        return new Zwd415Ratios(voltageRatio, currentRatio);
    }

    public Task<bool> SetVoltageRatioAsync(double ratio, CancellationToken ct = default)
        => IsPositiveFinite(ratio)
            ? WriteFloatAsync(RegVoltageRatio, ratio, ct)
            : Task.FromResult(false);

    public Task<bool> SetCurrentRatioAsync(double ratio, CancellationToken ct = default)
        => IsPositiveFinite(ratio)
            ? WriteFloatAsync(RegCurrentRatio, ratio, ct)
            : Task.FromResult(false);

    // ── 通信参数 ──

    public async Task<int?> ReadCommunicationAddressAsync(CancellationToken ct = default)
        => await ReadUInt16Async(RegCommunicationAddress, ct).ConfigureAwait(false) is { } value ? (int)value : null;

    /// <summary>写通信地址（1~255）；成功后同步 <see cref="SlaveAddress"/>，后续读写按新地址应答。</summary>
    public async Task<bool> SetCommunicationAddressAsync(int address, CancellationToken ct = default)
    {
        if (address is < 1 or > 255) return false;
        bool ok = await WriteUInt16Async(RegCommunicationAddress, (ushort)address, ct).ConfigureAwait(false);
        if (ok) SlaveAddress = (byte)address;
        return ok;
    }

    public async Task<int?> ReadBaudRateCodeAsync(CancellationToken ct = default)
        => await ReadUInt16Async(RegBaudRate, ct).ConfigureAwait(false) is { } value ? (int)value : null;

    /// <summary>写波特率代码（0~7）；仪表按新波特率应答后需重新以新参数连接。</summary>
    public async Task<bool> SetBaudRateCodeAsync(int code, CancellationToken ct = default)
    {
        if (code < 0 || code >= BaudRates.Count) return false;
        if (!await WriteUInt16Async(RegBaudRate, (ushort)code, ct).ConfigureAwait(false))
            return false;

        // 实测部分固件写入后回读会整体偏移（写 5 回读 7、写 3 回读 5）；
        // 写后校验回读，存在稳定偏移时按偏移修正重写，避免把 9600 误存成其他波特率。
        int? readBack = await ReadBaudRateCodeAsync(ct).ConfigureAwait(false);
        if (readBack == code) return true;
        if (readBack is not int actual) return false;

        int offset = actual - code;
        int corrected = code - offset;
        if (offset == 0 || corrected < 0 || corrected >= BaudRates.Count)
            return false;
        if (!await WriteUInt16Async(RegBaudRate, (ushort)corrected, ct).ConfigureAwait(false))
            return false;
        return await ReadBaudRateCodeAsync(ct).ConfigureAwait(false) == code;
    }

    /// <summary>波特率代码转实际波特率（0~7 → 300~38400）。</summary>
    public static bool TryGetBaudRate(int code, out int baudRate)
    {
        if (code >= 0 && code < BaudRates.Count)
        {
            baudRate = BaudRates[code];
            return true;
        }
        baudRate = 0;
        return false;
    }

    // ── 报警控制与输出对象 ──

    public async Task<bool?> ReadZeroAlarmEnabledAsync(CancellationToken ct = default)
        => await ReadUInt16Async(RegZeroAlarmEnabled, ct).ConfigureAwait(false) is { } value ? value != 0 : null;

    public Task<bool> SetZeroAlarmEnabledAsync(bool enabled, CancellationToken ct = default)
        => WriteUInt16Async(RegZeroAlarmEnabled, (ushort)(enabled ? 1 : 0), ct);

    public async Task<int?> ReadAlarmDelayAsync(CancellationToken ct = default)
        => await ReadUInt16Async(RegAlarmDelay, ct).ConfigureAwait(false) is { } value ? (int)value : null;

    public Task<bool> SetAlarmDelayAsync(int delay, CancellationToken ct = default)
        => delay is >= 0 and <= ushort.MaxValue
            ? WriteUInt16Async(RegAlarmDelay, (ushort)delay, ct)
            : Task.FromResult(false);

    public async Task<Zwd415AlarmTarget?> ReadAlarmObjectAsync(CancellationToken ct = default)
        => await ReadUInt32Async(RegAlarmObject, ct).ConfigureAwait(false) is { } value
            ? (Zwd415AlarmTarget)value
            : null;

    public Task<bool> SetAlarmObjectAsync(Zwd415AlarmTarget target, CancellationToken ct = default)
        => IsValidAlarmTarget(target)
            ? WriteUInt32Async(RegAlarmObject, (uint)target, ct)
            : Task.FromResult(false);

    public async Task<Zwd415AlarmTarget?> ReadAnalogOutputObjectAsync(CancellationToken ct = default)
        => await ReadUInt32Async(RegAnalogOutputObject, ct).ConfigureAwait(false) is { } value
            ? (Zwd415AlarmTarget)value
            : null;

    public Task<bool> SetAnalogOutputObjectAsync(Zwd415AlarmTarget target, CancellationToken ct = default)
        => IsValidAlarmTarget(target)
            ? WriteUInt32Async(RegAnalogOutputObject, (uint)target, ct)
            : Task.FromResult(false);

    private const Zwd415AlarmTarget AllAlarmTargets =
        Zwd415AlarmTarget.Voltage | Zwd415AlarmTarget.Current | Zwd415AlarmTarget.ActivePower
        | Zwd415AlarmTarget.PowerFactor | Zwd415AlarmTarget.Frequency;

    private static bool IsValidAlarmTarget(Zwd415AlarmTarget target)
        => (target & ~AllAlarmTargets) == 0;

    // ── 电能累计 ──

    public async Task<bool?> ReadEnergyAccumulatingAsync(CancellationToken ct = default)
    {
        ushort? value = await ReadUInt16Async(RegEnergyCommand, ct).ConfigureAwait(false);
        return value switch
        {
            0 => false,
            1 => true,
            _ => null
        };
    }

    public Task<bool> SendEnergyCommandAsync(Zwd415EnergyCommand command, CancellationToken ct = default)
        => Enum.IsDefined(command)
            ? WriteUInt16Async(RegEnergyCommand, (ushort)(int)command, ct)
            : Task.FromResult(false);

    // ── 测量模式 ──

    public async Task<Zwd415MeasurementMode?> ReadMeasurementModeAsync(CancellationToken ct = default)
    {
        ushort? value = await ReadUInt16Async(RegMeasurementMode, ct).ConfigureAwait(false);
        if (value is null) return null;
        return Enum.IsDefined(typeof(Zwd415MeasurementMode), (int)value.Value)
            ? (Zwd415MeasurementMode)value.Value
            : null;
    }

    public Task<bool> SetMeasurementModeAsync(Zwd415MeasurementMode mode, CancellationToken ct = default)
        => Enum.IsDefined(mode)
            ? WriteUInt16Async(RegMeasurementMode, (ushort)(int)mode, ct)
            : Task.FromResult(false);

    // ── 通用 Modbus 寄存器读写 ──

    /// <summary>FC03 读保持寄存器；count 1~125。无应答、CRC 错或字节数不符返回 null。</summary>
    public async Task<ushort[]?> ReadHoldingRegistersAsync(
        ushort startAddress, ushort count, CancellationToken ct = default)
    {
        if (!IsConnected || count is < 1 or > MaxReadRegisterCount) return null;

        byte slave = SlaveAddress;
        byte[] request = Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            FunctionReadHoldingRegisters,
            (byte)(startAddress >> 8),
            (byte)(startAddress & 0xFF),
            (byte)(count >> 8),
            (byte)(count & 0xFF)
        });

        byte[]? resp = await _channel.SendAndReceiveBytesAsync(
            request,
            3 + count * 2 + 2,
            60,
            500,
            ct,
            (header, length) => Crc16Helper.TryPeekReadResponseLength(
                header.AsSpan(0, length), count * 2, out int frameLength,
                expectedSlaveAddress: slave, functionCode: FunctionReadHoldingRegisters)
                ? frameLength
                : 0).ConfigureAwait(false);

        if (resp == null
            || !Crc16Helper.TryGetReadResponseFrameLength(
                resp, count * 2, out int frameLen,
                expectedSlaveAddress: slave, functionCode: FunctionReadHoldingRegisters))
            return null;

        if (resp[2] != count * 2 || !Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, frameLen)))
            return null;

        var registers = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            int offset = 3 + i * 2;
            registers[i] = (ushort)((resp[offset] << 8) | resp[offset + 1]);
        }
        return registers;
    }

    /// <summary>FC10 写多个寄存器（1~20 个），应答需与请求的地址/数量一致且 CRC 正确。</summary>
    public async Task<bool> WriteRegistersAsync(
        ushort startAddress, ushort[] values, CancellationToken ct = default)
    {
        if (!IsConnected || values == null || values.Length is < 1 or > MaxWriteRegisterCount) return false;

        byte slave = SlaveAddress;
        var payload = new byte[7 + values.Length * 2];
        payload[0] = slave;
        payload[1] = FunctionWriteMultipleRegisters;
        payload[2] = (byte)(startAddress >> 8);
        payload[3] = (byte)(startAddress & 0xFF);
        payload[4] = (byte)(values.Length >> 8);
        payload[5] = (byte)(values.Length & 0xFF);
        payload[6] = (byte)(values.Length * 2);
        for (int i = 0; i < values.Length; i++)
        {
            payload[7 + i * 2] = (byte)(values[i] >> 8);
            payload[8 + i * 2] = (byte)(values[i] & 0xFF);
        }

        byte[] request = Crc16Helper.AppendModbusCrc(payload);
        byte[]? resp = await _channel.SendAndReceiveBytesAsync(request, 8, 50, 500, ct).ConfigureAwait(false);
        if (resp == null || resp.Length < 8) return false;

        byte[] expected = Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            FunctionWriteMultipleRegisters,
            payload[2],
            payload[3],
            payload[4],
            payload[5]
        });
        return resp.AsSpan(0, 8).SequenceEqual(expected);
    }

    // ── 寄存器编解码 ──

    private async Task<double?> ReadFloatAsync(ushort address, CancellationToken ct)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(address, 2, ct).ConfigureAwait(false);
        if (registers == null) return null;
        return TryDecodeFloat(registers, 0, out double value) ? value : null;
    }

    private async Task<(double First, double Second)?> ReadFloatPairAsync(ushort address, CancellationToken ct)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(address, 4, ct).ConfigureAwait(false);
        if (registers == null
            || !TryDecodeFloat(registers, 0, out double first)
            || !TryDecodeFloat(registers, 2, out double second))
            return null;
        return (first, second);
    }

    private async Task<ushort?> ReadUInt16Async(ushort address, CancellationToken ct)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(address, 1, ct).ConfigureAwait(false);
        return registers?[0];
    }

    private async Task<uint?> ReadUInt32Async(ushort address, CancellationToken ct)
    {
        ushort[]? registers = await ReadHoldingRegistersAsync(address, 2, ct).ConfigureAwait(false);
        if (registers == null) return null;
        return ((uint)registers[0] << 16) | registers[1];
    }

    private Task<bool> WriteFloatAsync(ushort address, double value, CancellationToken ct)
    {
        if (!double.IsFinite(value)) return Task.FromResult(false);
        return WriteRegistersAsync(address, EncodeFloat(value), ct);
    }

    private Task<bool> WriteFloatPairAsync(ushort address, double first, double second, CancellationToken ct)
    {
        if (!double.IsFinite(first) || !double.IsFinite(second)) return Task.FromResult(false);
        ushort[] firstRegisters = EncodeFloat(first);
        ushort[] secondRegisters = EncodeFloat(second);
        return WriteRegistersAsync(address, new[]
        {
            firstRegisters[0], firstRegisters[1], secondRegisters[0], secondRegisters[1]
        }, ct);
    }

    private Task<bool> WriteUInt16Async(ushort address, ushort value, CancellationToken ct)
        => WriteRegistersAsync(address, new[] { value }, ct);

    private Task<bool> WriteUInt32Async(ushort address, uint value, CancellationToken ct)
        => WriteRegistersAsync(address, new[] { (ushort)(value >> 16), (ushort)(value & 0xFFFF) }, ct);

    /// <summary>从寄存器序列的指定偏移解出 IEEE-754 大端浮点（占 2 个寄存器）。</summary>
    public static bool TryDecodeFloat(ushort[] registers, int registerOffset, out double value)
    {
        value = 0;
        if (registers == null || registerOffset < 0 || registerOffset + 2 > registers.Length)
            return false;

        byte[] bytes =
        {
            (byte)(registers[registerOffset] >> 8),
            (byte)(registers[registerOffset] & 0xFF),
            (byte)(registers[registerOffset + 1] >> 8),
            (byte)(registers[registerOffset + 1] & 0xFF)
        };
        float parsed = Crc16Helper.ParseBigEndianFloat(bytes);
        if (!float.IsFinite(parsed)) return false;
        value = parsed;
        return true;
    }

    /// <summary>把 double 编码为 IEEE-754 大端浮点的 2 个寄存器（高字在前）。</summary>
    public static ushort[] EncodeFloat(double value)
    {
        float single = (float)value;
        Span<byte> littleEndian = stackalloc byte[4];
        BitConverter.TryWriteBytes(littleEndian, single);
        ushort high = (ushort)((littleEndian[3] << 8) | littleEndian[2]);
        ushort low = (ushort)((littleEndian[1] << 8) | littleEndian[0]);
        return new[] { high, low };
    }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;
}
