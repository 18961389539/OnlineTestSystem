using System.Globalization;
using System.IO.Ports;
using System.Text.RegularExpressions;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 康斯特 CONST218A / CONST211 负压表驱动，串口参数 9600, N, 8, 2（两停止位）。
/// 完整 SCPI 通信能力按《ConST218A SCPI 指令集 V0.0.11》分 partial 文件实现：
/// 本文件为传输与基础读取/清零；<c>.Scpi</c> 为低层查询与解析工具；<c>.Pressure</c>/<c>.System</c>/<c>.Datalogger</c>
/// 分别对应手册的压力、系统、数据管理三组指令。
/// </summary>
public sealed partial class Const218APressureMeter : IPressureMeter, IConst218ACommunicator
{
    /// <summary>
    /// <c>PRESsure:ZERO</c> 等指令的最低主程序固件版本（《ConST218A SCPI 指令集 V0.0.11》总注：
    /// 无单独标识的指令最低支持固件为 DPG_V4.0.01.03）。
    /// </summary>
    public const string MinimumZeroFirmwareVersion = "4.0.01.03";

    private static readonly Version MinimumZeroFirmware = new(4, 0, 1, 3);

    /// <summary>清零指令下发后等压力模块完成内部修正再查错误队列。</summary>
    private const int ZeroCommandSettleDelayMs = 300;

    private readonly ISerialChannel _channel;

    /// <summary>
    /// channel 可注入：默认新建实体串口（产线路径不变），
    /// 测试传入模拟通道即可验证协议层，不必插硬件。
    /// </summary>
    public Const218APressureMeter(ISerialChannel? channel = null) => _channel = channel ?? new SerialPortChannel();

    /// <summary>运行期串口参数；由 HardwareManager 按自动探测结果同步，默认保持原厂 9600,N,8,2。</summary>
    public int BaudRate { get; set; } = 9600;
    public StopBits StopBits { get; set; } = StopBits.Two;

    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, BaudRate, Parity.None, 8, StopBits, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    /// <summary>读一次真空度。只读命令，单帧干扰由 <see cref="SerialRetry"/> 兜住。</summary>
    public Task<double?> ReadPressureAsync(CancellationToken ct = default)
        => SerialRetry.RetryAsync(() => ReadPressureOnceAsync(ct), ct);

    private async Task<double?> ReadPressureOnceAsync(CancellationToken ct)
    {
        if (!IsConnected) return null;
        var raw = await _channel.SendAndReadLineAsync("PRESsure? 1", 400, ct);
        if (!TryParsePressureUnit(raw, out var unit, allowNumericCode: false) || unit != PressureUnit.KPa)
            return null;
        return ParsePressureResponse(raw);
    }

    public async Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        await _channel.SendAndReadLineAsync($"PRESsure:UNIT {(int)unit}", 200, ct);

        string? unitResponse = await _channel.SendAndReadLineAsync("PRESsure:UNIT?", 300, ct);
        if (TryParsePressureUnit(unitResponse, out var queriedUnit, allowNumericCode: true))
            return queriedUnit == unit;

        string? pressureResponse = await _channel.SendAndReadLineAsync("PRESsure? 1", 400, ct);
        return TryParsePressureUnit(pressureResponse, out var measuredUnit, allowNumericCode: false)
               && measuredUnit == unit;
    }

    /// <summary>读取仪表主程序/固件版本字符串（<c>SYSTem:VERSion?</c>）；无应答返回 null。</summary>
    public async Task<string?> ReadFirmwareVersionAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return null;
        string? raw = await _channel.SendAndReadLineAsync("SYSTem:VERSion?", 400, ct);
        string? text = raw?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>
    /// 仪表内压力模块清零（<c>PRESsure:ZERO</c>）。调用方必须先保证腔体通大气。
    /// 流程：固件版本门槛 → 表压类型检查（只允许表压 G）→ 清错误队列 → 清零 → 查错误队列。
    /// <c>*CLS</c> 与 <c>PRESsure:ZERO</c> 按指令集均无返回，用短超时发送并忽略超时，
    /// 与 <see cref="SwitchUnitAsync"/> 写 <c>PRESsure:UNIT</c> 的处理方式一致。
    /// </summary>
    public async Task<PressureZeroResult> ZeroModuleAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
            return new PressureZeroResult(PressureZeroOutcome.NotConnected, "Pressure meter is not connected.");

        string? versionRaw = await ReadFirmwareVersionAsync(ct);
        if (TryParseFirmwareVersion(versionRaw, out Version firmware)
            && firmware.CompareTo(MinimumZeroFirmware) < 0)
        {
            return new PressureZeroResult(
                PressureZeroOutcome.Unsupported,
                $"Firmware '{versionRaw}' is older than DPG_V{MinimumZeroFirmwareVersion} required by PRESsure:ZERO.");
        }

        // 表压表通大气时读数≈0，清零才有意义；绝压表在大气下清零会把当地大气压当零点，直接拒绝。
        string? typeRaw = await _channel.SendAndReadLineAsync("PRESsure:PTYPe?", 400, ct);
        string type = typeRaw?.Trim().ToUpperInvariant() ?? string.Empty;
        if (type.Length == 0)
            return new PressureZeroResult(PressureZeroOutcome.CommunicationError, "No reply to PRESsure:PTYPe?.");
        if (type != "G")
        {
            return new PressureZeroResult(
                PressureZeroOutcome.Unsupported,
                $"Pressure type '{typeRaw?.Trim()}' is not gauge (G); zero calibration refused.");
        }

        await _channel.SendAndReadLineAsync("*CLS", 150, ct);
        await _channel.SendAndReadLineAsync("PRESsure:ZERO", 150, ct);
        await Task.Delay(ZeroCommandSettleDelayMs, ct);

        string? errorRaw = await _channel.SendAndReadLineAsync("SYSTem:ERRor?", 400, ct);
        if (errorRaw == null)
            return new PressureZeroResult(PressureZeroOutcome.CommunicationError, "No reply to SYSTem:ERRor?.");

        if (!IsNoErrorResponse(errorRaw))
        {
            return new PressureZeroResult(
                PressureZeroOutcome.DeviceError,
                $"Instrument error after PRESsure:ZERO: {errorRaw.Trim()}");
        }

        return PressureZeroResult.Success($"PRESsure:ZERO accepted (firmware {versionRaw ?? "unknown"}).");
    }

    /// <summary>从版本应答中提取 x.y.z(.w) 版本号；应答格式不匹配返回 false（不阻断，由错误队列兜底）。</summary>
    public static bool TryParseFirmwareVersion(string? raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        Match match = Regex.Match(raw, @"(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?");
        if (!match.Success) return false;

        if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
            || !int.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int build))
            return false;

        int revision = 0;
        if (match.Groups[4].Success
            && !int.TryParse(match.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out revision))
            return false;

        version = new Version(major, minor, build, revision);
        return true;
    }

    /// <summary>解析 <c>SYSTem:ERRor?</c> 应答：0 / "0,\"No error\"" / 含 "No error" 视为无错误。</summary>
    public static bool IsNoErrorResponse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string text = raw.Trim();
        if (text.StartsWith('+')) text = text[1..].TrimStart();

        if (text == "0"
            || text.StartsWith("0,", StringComparison.Ordinal)
            || text.StartsWith("0 ", StringComparison.Ordinal))
            return true;

        return text.Contains("no error", StringComparison.OrdinalIgnoreCase);
    }

    public static double? ParsePressureResponse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var line = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line)) return null;

        // 格式 1: 逗号分隔，如 "-16.820,KPA"
        if (line.Contains(','))
        {
            var first = line.Split(',')[0].Trim();
            if (TryParseFiniteDouble(first, out double val))
                return Math.Abs(val);
        }

        // 格式 2: 冒号分隔，如 "001:F:MRMD:-000.137:KPA"
        if (line.Contains(':'))
        {
            var parts = line.Split(':');
            for (int i = parts.Length - 1; i >= 1; i--)
            {
                if (TryParseFiniteDouble(parts[i].Trim(), out double val))
                    return Math.Abs(val);
            }
        }

        // 兜底: 纯数值响应
        if (TryParseFiniteDouble(line, out double directVal))
            return Math.Abs(directVal);

        return null;
    }

    public static bool TryParsePressureUnit(string? raw, out PressureUnit unit, bool allowNumericCode = true)
    {
        unit = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var tokens = raw.Split(
            new[] { ',', ':', ';', '=', ' ', '\t', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries);

        var aliases = new (string Token, PressureUnit Unit)[]
        {
            ("KGFCM2", PressureUnit.KgfCm2),
            ("MMH2O", PressureUnit.MmH2O),
            ("MMHG", PressureUnit.MmHg),
            ("INH2O", PressureUnit.InH2O),
            ("INHG", PressureUnit.InHg),
            ("MBAR", PressureUnit.Mbar),
            ("KPA", PressureUnit.KPa),
            ("MPA", PressureUnit.MPa),
            ("BAR", PressureUnit.Bar),
            ("PSI", PressureUnit.Psi),
            ("PA", PressureUnit.Pa)
        };

        foreach (var rawToken in tokens)
        {
            string normalized = rawToken.ToUpperInvariant()
                .Replace(".", string.Empty)
                .Replace("_", string.Empty)
                .Replace("/", string.Empty);

            foreach (var (token, candidate) in aliases)
            {
                if (string.Equals(normalized, token, StringComparison.Ordinal))
                {
                    unit = candidate;
                    return true;
                }
            }
        }

        if (allowNumericCode)
        {
            foreach (var rawToken in tokens)
            {
                if (int.TryParse(rawToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int code)
                    && Enum.IsDefined(typeof(PressureUnit), code))
                {
                    unit = (PressureUnit)code;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseFiniteDouble(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value))
            return true;
        value = 0;
        return false;
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
