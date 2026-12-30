using System.Globalization;
using System.IO.Ports;
using OnlineTestSystem.Core.Interfaces;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Hardware.Drivers;

/// <summary>
/// 康斯特 CONST218A / CONST211 负压表驱动，串口参数 9600, N, 8, 2（两停止位）。
/// </summary>
public sealed class Const218APressureMeter : IPressureMeter
{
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
