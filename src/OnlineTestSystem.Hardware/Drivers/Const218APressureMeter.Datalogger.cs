using System.Globalization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Drivers;

// 手册 1.4 数据管理指令：记录类型/空间/文件索引/文件头/文件大小/启停/间隔/总览/文件列表/文件数据/文件名/满即覆写。
public sealed partial class Const218APressureMeter
{
    private const int DataloggerMaxReadLengthBytes = 10240;

    /// <summary><c>DATalogger:TYPE?</c> 查询记录类型（0 记录压力 / 1 记录压力+温度）。</summary>
    public async Task<Const218ADataloggerType?> ReadDataloggerTypeAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("DATalogger:TYPE?", QueryTimeoutMs, ct).ConfigureAwait(false));
        if (line == null || !TryParseInt(line, out int value)) return null;
        return Enum.IsDefined(typeof(Const218ADataloggerType), value)
            ? (Const218ADataloggerType)value
            : null;
    }

    /// <summary><c>DATalogger:TYPE &lt;0|1&gt;</c> 设置记录类型。</summary>
    public async Task<bool> SetDataloggerTypeAsync(Const218ADataloggerType type, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(type)) return false;
        return await WriteCheckedAsync($"DATalogger:TYPE {(int)type}", ct).ConfigureAwait(false);
    }

    /// <summary><c>DATalogger:SPACe?</c> 查询数据记录已占用空间百分比。</summary>
    public async Task<double?> ReadDataloggerUsedSpacePercentAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("DATalogger:SPACe?", QueryTimeoutMs, ct).ConfigureAwait(false));
        if (line == null) return null;
        return TryParseDouble(line.TrimEnd('%').Trim(), out double percent) ? percent : null;
    }

    /// <summary><c>DATalogger:SPACe &lt;password&gt;</c> 清除数据记录（手册用户密码 1234）。</summary>
    public async Task<bool> ClearDataloggerAsync(string password = "1234", CancellationToken ct = default)
    {
        string pwd = password?.Trim() ?? string.Empty;
        if (pwd.Length == 0 || pwd.Any(char.IsWhiteSpace) || pwd.Any(char.IsControl)) return false;
        return await WriteCheckedAsync($"DATalogger:SPACe {pwd}", ct).ConfigureAwait(false);
    }

    /// <summary><c>DATalogger:FILE?</c> 获取记录文件索引（起始下标, 尾后下标, 文件最大数量）。</summary>
    public async Task<Const218ADataloggerFileRange?> ReadDataloggerFileRangeAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("DATalogger:FILE?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseDataloggerFileRange(raw);
    }

    /// <summary>解析 <c>DATalogger:FILE?</c> 应答。</summary>
    public static Const218ADataloggerFileRange? ParseDataloggerFileRange(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 3) return null;
        if (!TryParseInt(fields[0], out int first)
            || !TryParseInt(fields[1], out int end)
            || !TryParseLong(fields[2], out long maxRaw))
            return null;
        // 无文件时部分固件把最大文件数返回为 0xFFFFFFFF（uint.MaxValue）或 -1，统一归为 -1。
        int max;
        if (maxRaw == uint.MaxValue || maxRaw == -1)
            max = -1;
        else if (maxRaw is >= 0 and <= int.MaxValue)
            max = (int)maxRaw;
        else
            return null;
        return new Const218ADataloggerFileRange(first, end, max);
    }

    /// <summary><c>DATalogger:FILEinfo? &lt;index&gt;</c> 获取指定记录文件的头信息（17 个字段）。</summary>
    public async Task<Const218ADataloggerFileInfo?> ReadDataloggerFileInfoAsync(int index, CancellationToken ct = default)
    {
        if (index < 0) return null;
        string? raw = await QueryAsync($"DATalogger:FILEinfo? {index}", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseDataloggerFileInfo(raw, index);
    }

    /// <summary>按逗号切分 <c>DATalogger:FILEinfo?</c> 应答（保留空字段以维持位置语义）。</summary>
    public static Const218ADataloggerFileInfo? ParseDataloggerFileInfo(string? raw, int index)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFieldsPreserveEmpty(line, ',');
        if (fields.Length == 0 || fields.All(string.IsNullOrEmpty)) return null;
        return new Const218ADataloggerFileInfo(index, fields);
    }

    /// <summary><c>DATalogger:FILEsize? &lt;index&gt;</c> 获取指定记录文件大小。</summary>
    public async Task<long?> ReadDataloggerFileSizeAsync(int index, CancellationToken ct = default)
    {
        if (index < 0) return null;
        string? line = FirstLine(await QueryAsync($"DATalogger:FILEsize? {index}", QueryTimeoutMs, ct).ConfigureAwait(false));
        return line != null && TryParseLong(line, out long size) ? size : null;
    }

    /// <summary><c>DATalogger:RUN?</c> 查询数据记录是否运行中（0 停止 / 1 运行）。</summary>
    public async Task<bool?> ReadDataloggerRunningAsync(CancellationToken ct = default)
        => ParseBoolFlag(await QueryAsync("DATalogger:RUN?", QueryTimeoutMs, ct).ConfigureAwait(false));

    /// <summary><c>DATalogger:RUN &lt;0|1&gt;</c> 开始/停止数据记录。</summary>
    public async Task<bool> SetDataloggerRunningAsync(bool running, CancellationToken ct = default)
        => await WriteCheckedAsync($"DATalogger:RUN {(running ? 1 : 0)}", ct).ConfigureAwait(false);

    /// <summary><c>DATalogger:INTErval?</c> 查询记录时间间隔（秒）。</summary>
    public async Task<double?> ReadDataloggerIntervalAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("DATalogger:INTErval?", QueryTimeoutMs, ct).ConfigureAwait(false));
        return line != null && TryParseDouble(line, out double seconds) ? seconds : null;
    }

    /// <summary><c>DATalogger:INTErval &lt;seconds&gt;</c> 设置记录时间间隔（0.1~99999 秒）。</summary>
    public async Task<bool> SetDataloggerIntervalAsync(double seconds, CancellationToken ct = default)
    {
        if (!double.IsFinite(seconds) || seconds < 0.1 || seconds > 99999) return false;
        // 手册：小于 1 时带一位小数，大于等于 1 时不带小数
        string text = seconds < 1
            ? seconds.ToString("0.0", CultureInfo.InvariantCulture)
            : Math.Round(seconds).ToString("0", CultureInfo.InvariantCulture);
        return await WriteCheckedAsync($"DATalogger:INTErval {text}", ct).ConfigureAwait(false);
    }

    /// <summary><c>DATalogger:INFO?</c> 查询记录总览（间隔、类型、已占用空间、起始下标、尾后下标、最大数量）。</summary>
    public async Task<Const218ADataloggerInfo?> ReadDataloggerInfoAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("DATalogger:INFO?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseDataloggerInfo(raw);
    }

    /// <summary>解析 <c>DATalogger:INFO?</c> 应答。</summary>
    public static Const218ADataloggerInfo? ParseDataloggerInfo(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 6) return null;
        if (!TryParseDouble(fields[0], out double interval)) return null;
        if (!TryParseInt(fields[1], out int type)) return null;
        if (!TryParseDouble(fields[2].TrimEnd('%'), out double usedSpace)) return null;
        if (!TryParseInt(fields[3], out int firstIndex)) return null;
        if (!TryParseInt(fields[4], out int endIndex)) return null;
        if (!TryParseInt(fields[5], out int maxCount)) return null;
        return new Const218ADataloggerInfo(interval, type, usedSpace, firstIndex, endIndex, maxCount);
    }

    /// <summary><c>DATalogger:LISTinfo? &lt;start&gt;,&lt;end&gt;</c> 获取指定范围记录文件的头信息列表。</summary>
    public async Task<IReadOnlyList<Const218ADataloggerFileInfo>?> ReadDataloggerFileListAsync(
        int startIndex, int endIndex, CancellationToken ct = default)
    {
        if (startIndex < 0 || endIndex < startIndex) return null;
        string? raw = await QueryAsync($"DATalogger:LISTinfo? {startIndex},{endIndex}", 1200, ct).ConfigureAwait(false);
        return ParseDataloggerFileList(raw, startIndex);
    }

    /// <summary>解析 <c>DATalogger:LISTinfo?</c> 应答：各文件头信息以分号分割，每个头内部字段以逗号分割。</summary>
    public static IReadOnlyList<Const218ADataloggerFileInfo>? ParseDataloggerFileList(string? raw, int startIndex)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;

        var files = new List<Const218ADataloggerFileInfo>();
        foreach (string chunk in line.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = chunk.Trim();
            if (trimmed.Length == 0) continue;
            string[] fields = SplitFieldsPreserveEmpty(trimmed, ',');
            if (fields.Length == 0 || fields.All(string.IsNullOrEmpty)) continue;
            files.Add(new Const218ADataloggerFileInfo(startIndex + files.Count, fields));
        }
        return files.Count > 0 ? files : null;
    }

    /// <summary><c>DATalogger:FILeDATa? &lt;index&gt;,&lt;address&gt;,&lt;length&gt;</c> 读取原始 base64 文本。</summary>
    public async Task<string?> ReadDataloggerFileDataRawAsync(
        int index, long address, int length, CancellationToken ct = default)
    {
        if (index < 0 || address < 0) return null;
        if (length is < 1 or > DataloggerMaxReadLengthBytes) return null;
        string? raw = await QueryAsync(
            $"DATalogger:FILeDATa? {index},{address},{length}", 2000, ct).ConfigureAwait(false);
        string? line = FirstLine(raw);
        return line?.Trim('"');
    }

    /// <summary><c>DATalogger:FILeDATa?</c> 读取并把 base64 文本解码为字节；解码失败返回 null。</summary>
    public async Task<byte[]?> ReadDataloggerFileDataAsync(
        int index, long address, int length, CancellationToken ct = default)
    {
        string? base64 = await ReadDataloggerFileDataRawAsync(index, address, length, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(base64)) return null;
        try
        {
            return Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary><c>DATalogger:FILeName &lt;name&gt;</c> 设置当前启动的记录文件名称。</summary>
    public async Task<bool> SetDataloggerFileNameAsync(string fileName, CancellationToken ct = default)
    {
        string name = fileName?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Any(char.IsWhiteSpace) || name.Any(char.IsControl) || name.Contains(','))
            return false;
        return await WriteCheckedAsync($"DATalogger:FILeName {name}", ct).ConfigureAwait(false);
    }

    /// <summary><c>DATalogger:OVERride?</c> 查询满即覆写功能是否开启。</summary>
    public async Task<bool?> ReadDataloggerOverrideAsync(CancellationToken ct = default)
        => ParseBoolFlag(await QueryAsync("DATalogger:OVERride?", QueryTimeoutMs, ct).ConfigureAwait(false));

    /// <summary><c>DATalogger:OVERride &lt;0|1&gt;</c> 设置满即覆写功能。</summary>
    public async Task<bool> SetDataloggerOverrideAsync(bool overwrite, CancellationToken ct = default)
        => await WriteCheckedAsync($"DATalogger:OVERride {(overwrite ? 1 : 0)}", ct).ConfigureAwait(false);
}
