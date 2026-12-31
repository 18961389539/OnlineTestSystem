using System.Globalization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Drivers;

// CONST218A SCPI 通信库：低层查询/写后校验与公共解析工具。
public sealed partial class Const218APressureMeter
{
    private const int QueryTimeoutMs = 400;
    private const int WriteTimeoutMs = 200;

    /// <summary>发送查询指令并返回原始应答文本；未连接或无应答返回 null。</summary>
    private async Task<string?> QueryAsync(string command, int timeoutMs = QueryTimeoutMs, CancellationToken ct = default)
    {
        if (!IsConnected) return null;
        return await _channel.SendAndReadLineAsync(command, timeoutMs, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 发送无返回（或短确认）的写指令，再读 <c>SYSTem:ERRor?</c> 确认仪表接受。
    /// 未连接、错误队列无应答、或栈顶不是 No error 都返回 false。
    /// </summary>
    private async Task<bool> WriteCheckedAsync(string command, CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        await _channel.SendAndReadLineAsync(command, WriteTimeoutMs, ct).ConfigureAwait(false);
        Const218AScpiError? error = await ReadErrorQueueAsync(ct).ConfigureAwait(false);
        return error is { IsNoError: true };
    }

    // ── IEEE 488.2 共同指令 ──

    /// <summary><c>*CLS</c> 清除错误队列（指令无返回）。</summary>
    public async Task<bool> ClearStatusAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return false;
        await _channel.SendAndReadLineAsync("*CLS", 150, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary><c>*IDN?</c> 读取仪器标识（厂商、型号、序列号、产品 Id&amp;软件版本）。</summary>
    public async Task<Const218ADeviceIdentity?> ReadIdentityAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("*IDN?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseIdentity(raw);
    }

    /// <summary><c>*RST</c> 主程序复位：手册规定先返回 OK 再复位，收到 OK 即视为已受理。</summary>
    public async Task<bool> ResetDeviceAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("*RST", 800, ct).ConfigureAwait(false);
        string? line = FirstLine(raw);
        return line != null && line.StartsWith("OK", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 解析 <c>*IDN?</c> 应答：手册格式为 厂商, 型号, 产品序列号, 产品ID&amp;软件版本号。
    /// 字段不足时仍尽量返回已解析部分，原始文本保留在 Raw。
    /// </summary>
    public static Const218ADeviceIdentity? ParseIdentity(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;

        string[] fields = line.Split(',').Select(x => x.Trim()).ToArray();
        if (fields.Length >= 4)
        {
            string fourth = fields[3];
            string productId = fourth;
            string? softwareVersion = null;
            int amp = fourth.IndexOf('&');
            if (amp >= 0)
            {
                productId = fourth[..amp].Trim();
                string version = fourth[(amp + 1)..].Trim();
                softwareVersion = version.Length > 0 ? version : null;
            }
            return new Const218ADeviceIdentity(fields[0], fields[1], fields[2], productId, softwareVersion, line);
        }

        if (fields.Length == 3)
            return new Const218ADeviceIdentity(fields[0], fields[1], fields[2], string.Empty, null, line);
        if (fields.Length == 2)
            return new Const218ADeviceIdentity(fields[0], fields[1], string.Empty, string.Empty, null, line);

        return new Const218ADeviceIdentity(line, string.Empty, string.Empty, string.Empty, null, line);
    }

    // ── 错误队列 ──

    /// <summary><c>SYSTem:ERRor?</c> 读取并解析错误队列栈顶条目；无应答返回 null。</summary>
    public async Task<Const218AScpiError?> ReadErrorQueueAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:ERRor?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseErrorResponse(raw);
    }

    /// <summary>
    /// 解析错误队列应答：<c>"0,\"No error\""</c> → Code 0；<c>"-200,\"Execution error\""</c> → Code -200。
    /// 无法解析为数字错误码的非空应答按 Code -1 返回并保留原文，绝不当作无错误。
    /// </summary>
    public static Const218AScpiError? ParseErrorResponse(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;

        int comma = line.IndexOf(',');
        string codePart = (comma >= 0 ? line[..comma] : line).Trim();
        string messagePart = comma >= 0 ? line[(comma + 1)..].Trim().Trim('"') : string.Empty;

        if (TryParseInt(codePart, out int code))
            return new Const218AScpiError(code, messagePart, line);

        if (IsNoErrorResponse(line))
            return new Const218AScpiError(0, messagePart.Length > 0 ? messagePart : "No error", line);

        return new Const218AScpiError(-1, line, line);
    }

    // ── 公共解析工具 ──

    /// <summary>取应答的第一行非空文本并去空白；空应答返回 null（仪表应答也可能以 \r/\n 结尾）。</summary>
    private static string? FirstLine(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string[] lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return null;
    }

    /// <summary>按分隔符切分应答为去空白字段（保留空字段的版本见 <see cref="SplitFieldsPreserveEmpty"/>）。</summary>
    private static string[] SplitFields(string raw, params char[] separators)
        => raw.Split(separators, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToArray();

    /// <summary>按分隔符切分并保留空字段（记录文件头等位置敏感应答用）。</summary>
    private static string[] SplitFieldsPreserveEmpty(string raw, params char[] separators)
        => raw.Split(separators).Select(x => x.Trim()).ToArray();

    private static string FormatDouble(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryParseInt(string? text, out int value)
        => int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryParseLong(string? text, out long value)
        => long.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryParseDouble(string? text, out double value)
        => TryParseFiniteDouble(text?.Trim() ?? string.Empty, out value);

    /// <summary>解析 0/1 开关量应答（可带引号/正号）；其它值返回 null。</summary>
    private static bool? ParseBoolFlag(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string text = line.Trim('"').TrimStart('+');
        if (text == "0") return false;
        if (text == "1") return true;
        return null;
    }

    /// <summary>
    /// 把仪表返回的单位字段（数字 Id 或名称别名，如 <c>KPA</c>、<c>inH2O@4°C</c>、<c>kgf/cm2</c>）
    /// 解析为 SCPI 单位 Id 与对应枚举；无法识别返回 false。
    /// </summary>
    public static bool TryResolvePressureUnit(string? token, out int unitId, out PressureUnit? unit)
    {
        unitId = 0;
        unit = null;
        if (string.IsNullOrWhiteSpace(token)) return false;

        string trimmed = token.Trim().Trim('"');
        if (TryParseInt(trimmed, out int numeric))
        {
            unitId = numeric;
            unit = Enum.IsDefined(typeof(PressureUnit), numeric) ? (PressureUnit)numeric : null;
            return true;
        }

        string normalized = trimmed.ToUpperInvariant().Replace(" ", string.Empty);
        int at = normalized.IndexOf('@');
        if (at >= 0) normalized = normalized[..at];
        normalized = normalized.Replace(".", string.Empty).Replace("_", string.Empty).Replace("/", string.Empty);

        int? id = normalized switch
        {
            "KPA" => (int)PressureUnit.KPa,
            "PA" => (int)PressureUnit.Pa,
            "MPA" => (int)PressureUnit.MPa,
            "BAR" => (int)PressureUnit.Bar,
            "MBAR" => (int)PressureUnit.Mbar,
            "PSI" => (int)PressureUnit.Psi,
            "KGFCM2" => (int)PressureUnit.KgfCm2,
            "INH2O" => (int)PressureUnit.InH2O,
            "MMH2O" => (int)PressureUnit.MmH2O,
            "INHG" => (int)PressureUnit.InHg,
            "MMHG" => (int)PressureUnit.MmHg,
            _ => null
        };

        if (id == null) return false;
        unitId = id.Value;
        unit = (PressureUnit)id.Value;
        return true;
    }

    /// <summary>把数字 Id 映射为 <see cref="PressureUnit"/>；未收录的 Id 返回 null（保留原 Id 不回退）。</summary>
    private static PressureUnit? UnitFromId(int unitId)
        => Enum.IsDefined(typeof(PressureUnit), unitId) ? (PressureUnit)unitId : null;
}
