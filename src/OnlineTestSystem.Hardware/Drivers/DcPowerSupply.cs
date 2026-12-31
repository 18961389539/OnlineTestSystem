using System.Globalization;
using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 数控型直流电源驱动（6206/6209/6210/6218/6236/6260/6275/6290/62120/62150 系列），
/// 串口参数默认 9600, N, 8, 1，支持 Modbus RTU 与 SCPI 两种通讯模式（面板 COMMU 切换）。
/// </summary>
public sealed partial class DcPowerSupply : IPowerSupply, IDcPowerSupplyCommunicator
{
    // Modbus 寄存器地址（十进制，见说明书「寄存器地址及功能列表」）
    public const ushort RegOutputVoltage = 1000;
    public const ushort RegOutputCurrent = 1001;
    public const ushort RegDeviceStatus = 1007;
    public const ushort RegSetVoltage = 2001;
    public const ushort RegSetCurrent = 2002;
    public const ushort RegOverVoltage = 2003;
    public const ushort RegOverCurrent = 2005;
    public const ushort RegOutputControl = 2016;

    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public DcPowerSupply(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认 9600,N,8,1。</summary>
    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.One;

    /// <summary>从站地址（出厂默认 1，有效 1~247）。</summary>
    public byte SlaveAddress { get; set; } = 0x01;

    /// <summary>通讯模式：Modbus RTU（寄存器）或 SCPI（文本指令）。</summary>
    public PowerSupplyProtocol Protocol { get; set; } = PowerSupplyProtocol.ModbusRtu;

    /// <summary>
    /// 电压/电流显示小数位：出厂由电源规格决定（如 50V300A 为电压 2 位、电流 1 位），
    /// 决定 Modbus 定点数与实际物理量的换算。
    /// </summary>
    public int VoltageDecimals { get; set; } = 2;
    public int CurrentDecimals { get; set; } = 1;

    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, BaudRate, Parity.None, 8, StopBits, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    public Task<PowerSupplyReading?> ReadAsync(CancellationToken ct = default)
        => Protocol == PowerSupplyProtocol.Scpi
            ? SerialRetry.RetryAsync(() => ReadScpiOnceAsync(ct), ct)
            : SerialRetry.RetryAsync(() => ReadRtuOnceAsync(ct), ct);

    public Task<bool> SetVoltageAsync(double voltage, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi)
            return SetScpiValueAsync("VOLT", "VOLT?", voltage, ScpiTolerance(VoltageDecimals), ct);

        if (!TryValueToRaw(voltage, VoltageDecimals, out ushort raw))
            return Task.FromResult(false);
        return WriteRegisterBlockAsync(RegSetVoltage, ct, raw);
    }

    public Task<bool> SetCurrentAsync(double current, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi)
            return SetScpiValueAsync("CURR", "CURR?", current, ScpiTolerance(CurrentDecimals), ct);

        if (!TryValueToRaw(current, CurrentDecimals, out ushort raw))
            return Task.FromResult(false);
        return WriteRegisterBlockAsync(RegSetCurrent, ct, raw);
    }

    public Task<bool> ApplyAsync(double voltage, double current, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi)
            return ApplyScpiAsync(voltage, current, ct);

        if (!TryValueToRaw(voltage, VoltageDecimals, out ushort vRaw)
            || !TryValueToRaw(current, CurrentDecimals, out ushort cRaw))
            return Task.FromResult(false);

        // 2001/2002 地址连续，一帧 FC10 写两个寄存器（与手册范例 2 一致）
        return WriteRegisterBlockAsync(RegSetVoltage, ct, vRaw, cRaw);
    }

    public Task<bool> SetOutputAsync(bool on, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi)
            return SetScpiOutputAsync(on, ct);

        // 2016：0 停止输出，非 0 启动输出；手册启动示例写 0xFFFF
        return WriteRegisterBlockAsync(RegOutputControl, ct, (ushort)(on ? 0xFFFF : 0x0000));
    }

    public async Task<bool> SetProtectionAsync(double overVoltage, double overCurrent, CancellationToken ct = default)
    {
        if (Protocol == PowerSupplyProtocol.Scpi)
        {
            bool ov = await SetScpiValueAsync("VOLT:PROT", "VOLT:PROT?", overVoltage, ScpiTolerance(VoltageDecimals), ct);
            bool oc = await SetScpiValueAsync("CURR:PROT", "CURR:PROT?", overCurrent, ScpiTolerance(CurrentDecimals), ct);
            return ov && oc;
        }

        if (!TryValueToRaw(overVoltage, VoltageDecimals, out ushort ovRaw)
            || !TryValueToRaw(overCurrent, CurrentDecimals, out ushort ocRaw))
            return false;

        // 2003 过压、2005 过流之间隔着保留寄存器 2004，只能分两帧写
        bool a = await WriteRegisterBlockAsync(RegOverVoltage, ct, ovRaw);
        bool b = await WriteRegisterBlockAsync(RegOverCurrent, ct, ocRaw);
        return a && b;
    }

    // ── Modbus RTU ───────────────────────────────────────────────────────

    private async Task<PowerSupplyReading?> ReadRtuOnceAsync(CancellationToken ct)
    {
        if (!IsConnected) return null;

        var voltageCurrent = await ReadInputRegistersAsync(RegOutputVoltage, 2, ct);
        if (voltageCurrent == null) return null;

        var status = await ReadInputRegistersAsync(RegDeviceStatus, 1, ct);
        if (status == null) return null;

        double voltage = RawToValue(voltageCurrent[0], VoltageDecimals);
        double current = RawToValue(voltageCurrent[1], CurrentDecimals);
        return DecodeRtuStatus(status[0], voltage, current);
    }

    /// <summary>FC04 读输入寄存器（测量值/状态区，如 1000/1001/1007）。</summary>
    public Task<ushort[]?> ReadInputRegistersAsync(ushort address, ushort count, CancellationToken ct = default)
        => ReadRegistersByFunctionAsync(0x04, address, count, ct);

    /// <summary>FC03 读保持寄存器（配置区 2000~2022）。</summary>
    public Task<ushort[]?> ReadHoldingRegistersAsync(ushort address, ushort count, CancellationToken ct = default)
        => ReadRegistersByFunctionAsync(0x03, address, count, ct);

    private async Task<bool> WriteRegisterBlockAsync(ushort startAddress, CancellationToken ct, params ushort[] values)
    {
        if (!IsConnected) return false;

        var request = BuildWriteRegistersRequest(SlaveAddress, startAddress, values);
        var resp = await _channel.SendAndReceiveBytesAsync(request, 8, 50, 500, ct);
        if (resp == null || resp.Length < 8) return false;

        // FC10 标准应答：地址 + 0x10 + 起始地址 + 寄存器数量 + CRC，共 8 字节
        var expected = Crc16Helper.AppendModbusCrc(new byte[]
        {
            SlaveAddress,
            0x10,
            (byte)(startAddress >> 8),
            (byte)(startAddress & 0xFF),
            (byte)(values.Length >> 8),
            (byte)(values.Length & 0xFF)
        });
        return resp.AsSpan(0, 8).SequenceEqual(expected);
    }

    /// <summary>构造 FC04 读输入寄存器请求（手册范例：01 04 03 e8 00 02 f1 bb）。</summary>
    public static byte[] BuildReadRequest(byte slave, ushort address, ushort count)
        => Crc16Helper.AppendModbusCrc(new byte[]
        {
            slave,
            0x04,
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            (byte)(count >> 8),
            (byte)(count & 0xFF)
        });

    /// <summary>构造 FC10 写多个寄存器请求（手册范例 2：01 10 07 d1 00 02 04 0e d8 01 00 9a 4c）。</summary>
    public static byte[] BuildWriteRegistersRequest(byte slave, ushort startAddress, params ushort[] values)
    {
        if (values.Length is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(values), "Register count must be 1..20.");

        var payload = new byte[7 + values.Length * 2];
        payload[0] = slave;
        payload[1] = 0x10;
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
        return Crc16Helper.AppendModbusCrc(payload);
    }

    /// <summary>解析 FC04/FC03 读寄存器响应（手册范例：01 04 04 0e d8 01 00 78 c7）。</summary>
    public static bool TryParseReadResponse(
        byte[]? resp, byte slave, int registerCount, out ushort[] registers, byte functionCode = 0x04)
    {
        registers = Array.Empty<ushort>();
        if (resp == null) return false;
        if (!Crc16Helper.TryGetReadResponseFrameLength(
                resp, registerCount * 2, out int frameLen, expectedSlaveAddress: slave, functionCode: functionCode))
            return false;
        if (!Crc16Helper.VerifyModbusCrc(resp.AsSpan(0, frameLen))) return false;

        var result = new ushort[registerCount];
        for (int i = 0; i < registerCount; i++)
        {
            int offset = 3 + i * 2;
            result[i] = (ushort)((resp[offset] << 8) | resp[offset + 1]);
        }
        registers = result;
        return true;
    }

    /// <summary>响应头帧长解析：从站/功能码不符返回 0，交由上层判失败。</summary>
    public static int PeekReadResponseLength(
        byte[] header, int count, byte slave, int registerCount, byte functionCode = 0x04)
    {
        if (count < 3) return 0;
        if (header[0] != slave || header[1] != functionCode) return 0;
        int byteCount = header[2];
        if (byteCount < registerCount * 2) return 0;
        return 3 + byteCount + 2;
    }

    /// <summary>解析 1007 设备状态位（位 0 输出、位 1 恒流、位 2 恒压、位 4~6 保护、位 15 故障）。</summary>
    public static PowerSupplyReading DecodeRtuStatus(ushort status, double voltage, double current)
        => new(
            voltage,
            current,
            IsOutputOn: (status & 0x0001) != 0,
            IsConstantCurrent: (status & 0x0002) != 0,
            IsConstantVoltage: (status & 0x0004) != 0,
            IsOverTemperature: (status & 0x0010) != 0,
            IsOverCurrent: (status & 0x0020) != 0,
            IsOverVoltage: (status & 0x0040) != 0,
            IsFault: (status & 0x8000) != 0);

    /// <summary>定点数转物理量：raw / 10^decimals。</summary>
    public static double RawToValue(ushort raw, int decimals)
    {
        int d = Math.Clamp(decimals, 0, 4);
        return Math.Round(raw / Math.Pow(10, d), d, MidpointRounding.AwayFromZero);
    }

    /// <summary>物理量转寄存器定点数；非有限数、负数或超出 16 位范围返回 false。</summary>
    public static bool TryValueToRaw(double value, int decimals, out ushort raw)
    {
        raw = 0;
        if (!double.IsFinite(value) || value < 0) return false;

        int d = Math.Clamp(decimals, 0, 4);
        double scaled = Math.Round(value * Math.Pow(10, d), MidpointRounding.AwayFromZero);
        if (scaled > ushort.MaxValue) return false;

        raw = (ushort)scaled;
        return true;
    }

    // ── SCPI ─────────────────────────────────────────────────────────────

    private async Task<PowerSupplyReading?> ReadScpiOnceAsync(CancellationToken ct)
    {
        if (!IsConnected) return null;

        double? voltage = ParseScpiNumber(await _channel.SendAndReadLineAsync("MEAS:VOLT?", 400, ct));
        if (voltage is not double v || !double.IsFinite(v) || v < 0 || v > 2000) return null;

        double? current = ParseScpiNumber(await _channel.SendAndReadLineAsync("MEAS:CURR?", 400, ct));
        if (current is not double c || !double.IsFinite(c) || c < 0 || c > 2000) return null;

        bool? outputOn = ParseScpiBool(await _channel.SendAndReadLineAsync("OUTP?", 300, ct));
        if (outputOn == null) return null;

        string? condition = await _channel.SendAndReadLineAsync("MEAS:OUTP:COND?", 300, ct);
        bool cc = condition?.Contains("CC", StringComparison.OrdinalIgnoreCase) == true;
        bool cv = condition?.Contains("CV", StringComparison.OrdinalIgnoreCase) == true;

        // SCPI 指令集不暴露过温/过流/过压/故障位，只报告输出状态与 CV/CC 模式
        return new PowerSupplyReading(v, c, outputOn.Value, cc, cv, false, false, false, false);
    }

    private async Task<bool> SetScpiValueAsync(
        string setCommand, string queryCommand, double value, double tolerance, CancellationToken ct)
    {
        if (!IsConnected) return false;
        if (!double.IsFinite(value) || value < 0) return false;

        await _channel.SendAndReadLineAsync($"{setCommand} {FormatScpiNumber(value)}", 300, ct);

        double? actual = ParseScpiNumber(await _channel.SendAndReadLineAsync(queryCommand, 400, ct));
        return actual.HasValue && Math.Abs(actual.Value - value) <= tolerance;
    }

    private async Task<bool> ApplyScpiAsync(double voltage, double current, CancellationToken ct)
    {
        if (!IsConnected) return false;
        if (!double.IsFinite(voltage) || voltage < 0 || !double.IsFinite(current) || current < 0) return false;

        await _channel.SendAndReadLineAsync(
            $"APPL {FormatScpiNumber(voltage)},{FormatScpiNumber(current)}", 300, ct);

        string? raw = await _channel.SendAndReadLineAsync("APPL?", 400, ct);
        if (!TryParseScpiPair(raw, out double actualVoltage, out double actualCurrent)) return false;

        return Math.Abs(actualVoltage - voltage) <= ScpiTolerance(VoltageDecimals)
               && Math.Abs(actualCurrent - current) <= ScpiTolerance(CurrentDecimals);
    }

    private async Task<bool> SetScpiOutputAsync(bool on, CancellationToken ct)
    {
        if (!IsConnected) return false;

        await _channel.SendAndReadLineAsync($"OUTP {(on ? "ON" : "OFF")}", 300, ct);

        bool? actual = ParseScpiBool(await _channel.SendAndReadLineAsync("OUTP?", 400, ct));
        return actual == on;
    }

    private static string FormatScpiNumber(double value)
        => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>按显示分辨率取半个最小刻度作为设定回读的容差。</summary>
    private static double ScpiTolerance(int decimals)
        => Math.Pow(10, -Math.Clamp(decimals, 0, 4)) / 2;

    private static double? ParseScpiNumber(string? raw)
        => TryParseScpiNumber(raw, out double value) ? value : null;

    private static bool? ParseScpiBool(string? raw)
        => TryParseScpiBool(raw, out bool value) ? value : null;

    /// <summary>解析 SCPI 数值应答（<NRf>，允许附带 V/A 单位后缀）。</summary>
    public static bool TryParseScpiNumber(string? raw, out double value)
    {
        value = 0;
        string? line = FirstLine(raw);
        if (line == null) return false;

        string token = line.TrimEnd('V', 'v', 'A', 'a').Trim();
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               && double.IsFinite(value);
    }

    /// <summary>解析 SCPI 布尔应答（0|1|ON|OFF）。</summary>
    public static bool TryParseScpiBool(string? raw, out bool value)
    {
        value = false;
        string? line = FirstLine(raw);
        if (line == null) return false;

        switch (line.ToUpperInvariant())
        {
            case "1":
            case "ON":
            case "TRUE":
                value = true;
                return true;
            case "0":
            case "OFF":
            case "FALSE":
                value = false;
                return true;
            default:
                return false;
        }
    }

    /// <summary>解析 APPLy? 应答 "&lt;电压&gt;,&lt;电流&gt;"。</summary>
    public static bool TryParseScpiPair(string? raw, out double first, out double second)
    {
        first = 0;
        second = 0;
        string? line = FirstLine(raw);
        if (line == null) return false;

        var parts = line.Split(',');
        if (parts.Length < 2) return false;

        return TryParseScpiNumber(parts[0], out first)
               && TryParseScpiNumber(parts[1], out second);
    }

    private static string? FirstLine(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
