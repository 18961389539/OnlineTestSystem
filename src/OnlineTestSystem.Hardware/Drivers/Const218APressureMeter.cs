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
    private readonly SerialPortChannel _channel = new();
    public bool IsConnected => _channel.IsOpen;
    public event Action<string>? FrameLogged
    {
        add => _channel.RawFrameLogged += value;
        remove => _channel.RawFrameLogged -= value;
    }

    public Task ConnectAsync(string portName, CancellationToken ct = default)
        => _channel.OpenAsync(portName, 9600, Parity.None, 8, StopBits.Two, ct);

    public Task DisconnectAsync() => _channel.CloseAsync();

    public async Task<double?> ReadPressureAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return null;
        var raw = await _channel.SendAndReadLineAsync("PRESsure? 1", 400, ct);
        return ParsePressureResponse(raw);
    }

    public async Task<bool> SwitchUnitAsync(PressureUnit unit, CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        await _channel.SendAndReadLineAsync($"PRESsure:UNIT {(int)unit}", 200, ct);
        return true;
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

    private static bool TryParseFiniteDouble(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value))
            return true;
        value = 0;
        return false;
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
