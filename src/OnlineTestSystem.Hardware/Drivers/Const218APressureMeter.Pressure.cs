using System.Globalization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Drivers;

// 手册 1.2 压力指令：读取/单位/量程/分辨率/滤波/峰峰值/去皮/速率/单位列表/自定义单位/过压记录/校准提醒。
public sealed partial class Const218APressureMeter
{
    // ── 压力读取 ──

    /// <summary><c>PRESsure? &lt;0|1|2&gt;</c> 按指定格式读取压力（及温度）；Value 保留带符号原值。</summary>
    public async Task<Const218APressureReading?> ReadPressureDetailedAsync(
        Const218APressureReadMode mode = Const218APressureReadMode.ValueWithUnitId,
        CancellationToken ct = default)
    {
        string? raw = await QueryAsync($"PRESsure? {(int)mode}", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParsePressureReading(raw, mode);
    }

    /// <summary>解析 <c>PRESsure? &lt;mode&gt;</c> 应答（兼容逗号格式与老固件冒号格式）。</summary>
    public static Const218APressureReading? ParsePressureReading(string? raw, Const218APressureReadMode mode)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;

        // 老固件冒号格式（如 "001:F:MRMD:-000.137:KPA"），无逗号且用于单位名称格式
        if (!line.Contains(',') && line.Contains(':'))
        {
            string[] parts = line.Split(':');
            double? legacyValue = null;
            string? unitToken = null;
            for (int i = parts.Length - 1; i >= 1; i--)
            {
                string token = parts[i].Trim();
                if (legacyValue == null && TryParseDouble(token, out double parsed))
                {
                    legacyValue = parsed;
                    continue;
                }
                if (unitToken == null && TryResolvePressureUnit(token, out _, out _))
                    unitToken = token;
            }
            if (legacyValue == null) return null;

            int? legacyUnitId = null;
            PressureUnit? legacyUnit = null;
            if (unitToken != null && TryResolvePressureUnit(unitToken, out int uid, out PressureUnit? unit))
            {
                legacyUnitId = uid;
                legacyUnit = unit;
            }
            return new Const218APressureReading(legacyValue.Value, legacyUnitId, legacyUnit);
        }

        string[] fields = SplitFields(line, ',');
        if (fields.Length == 0 || !TryParseDouble(fields[0], out double value)) return null;

        int? unitId = null;
        PressureUnit? pressureUnit = null;
        if (fields.Length >= 2 && TryResolvePressureUnit(fields[1], out int parsedUnitId, out PressureUnit? parsedUnit))
        {
            unitId = parsedUnitId;
            pressureUnit = parsedUnit;
        }

        double? temperature = null;
        int? temperatureUnitId = null;
        if (mode == Const218APressureReadMode.ValueWithUnitIdAndTemperature)
        {
            if (fields.Length >= 3 && TryParseDouble(fields[2], out double parsedTemperature))
                temperature = parsedTemperature;
            if (fields.Length >= 4 && TryParseInt(fields[3], out int parsedTemperatureUnit))
                temperatureUnitId = parsedTemperatureUnit;
        }

        return new Const218APressureReading(value, unitId, pressureUnit, temperature, temperatureUnitId);
    }

    // ── 压力单位 ──

    /// <summary><c>PRESsure:UNIT? 0</c> 读取当前压力单位 Id。</summary>
    public async Task<int?> ReadUnitIdAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("PRESsure:UNIT? 0", QueryTimeoutMs, ct).ConfigureAwait(false));
        return line != null && TryParseInt(line, out int unitId) ? unitId : null;
    }

    /// <summary><c>PRESsure:UNIT? 1</c> 读取当前压力单位名称。</summary>
    public async Task<string?> ReadUnitNameAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("PRESsure:UNIT? 1", QueryTimeoutMs, ct).ConfigureAwait(false));
        return line?.Trim('"');
    }

    /// <summary><c>PRESsure:UNIT? 2</c> 读取当前压力单位 Id 与名称。</summary>
    public async Task<Const218AUnitInfo?> ReadUnitInfoAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:UNIT? 2", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseUnitInfo(raw);
    }

    /// <summary>解析 <c>PRESsure:UNIT? 2</c> 应答：单位 Id, 单位名称。</summary>
    public static Const218AUnitInfo? ParseUnitInfo(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',');
        if (fields.Length == 0) return null;

        int? unitId = TryParseInt(fields[0], out int parsedId) ? parsedId : null;
        string? unitName = fields.Length >= 2 ? fields[1].Trim('"') : (unitId == null ? line.Trim('"') : null);
        return new Const218AUnitInfo(unitId, unitName);
    }

    /// <summary><c>PRESsure:UNIT &lt;Id&gt;</c> 按单位 Id 设置压力单位。</summary>
    public async Task<bool> SetUnitByIdAsync(int unitId, CancellationToken ct = default)
    {
        if (unitId <= 0) return false;
        return await WriteCheckedAsync($"PRESsure:UNIT {unitId}", ct).ConfigureAwait(false);
    }

    /// <summary><c>PRESsure:UNIT &lt;Name&gt;</c> 按单位名称设置压力单位。</summary>
    public async Task<bool> SetUnitByNameAsync(string unitName, CancellationToken ct = default)
    {
        string name = unitName?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Any(char.IsWhiteSpace) || name.Any(char.IsControl)) return false;
        return await WriteCheckedAsync($"PRESsure:UNIT {name}", ct).ConfigureAwait(false);
    }

    /// <summary><c>PRESsure:UNIT:NEXT &lt;1|-1&gt;</c> 按单位列表向下(1)/向上(-1)切换。</summary>
    public async Task<bool> StepUnitAsync(int direction = 1, CancellationToken ct = default)
        => await WriteCheckedAsync($"PRESsure:UNIT:NEXT {(direction < 0 ? -1 : 1)}", ct).ConfigureAwait(false);

    // ── 类型 / 在线 / 量程 ──

    /// <summary><c>PRESsure:PTYPe?</c> 读取表头表压/绝压类型。</summary>
    public async Task<Const218APressureType?> ReadPressureTypeAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:PTYPe?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParsePressureType(raw);
    }

    /// <summary>解析 <c>PRESsure:PTYPe?</c> 应答：G 表压 / A 绝压。</summary>
    public static Const218APressureType? ParsePressureType(string? raw)
    {
        string? line = FirstLine(raw)?.Trim('"').ToUpperInvariant();
        if (string.IsNullOrEmpty(line)) return null;
        return line[0] switch
        {
            'G' => Const218APressureType.Gauge,
            'A' => Const218APressureType.Absolute,
            _ => null
        };
    }

    /// <summary><c>PRESsure:ONLine?</c> 查询压力模块是否在线（0 不在线 / 1 在线）。</summary>
    public async Task<bool?> ReadPressureModuleOnlineAsync(CancellationToken ct = default)
        => ParseBoolFlag(await QueryAsync("PRESsure:ONLine?", QueryTimeoutMs, ct).ConfigureAwait(false));

    /// <summary><c>PRESsure:RANGe? &lt;0|1&gt;</c> 读取压力量程；<paramref name="useUnitName"/> 为 true 时单位字段用名称。</summary>
    public async Task<Const218APressureRange?> ReadPressureRangeAsync(bool useUnitName = false, CancellationToken ct = default)
    {
        string? raw = await QueryAsync($"PRESsure:RANGe? {(useUnitName ? 1 : 0)}", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParsePressureRange(raw);
    }

    /// <summary>解析 <c>PRESsure:RANGe?</c> 应答：量程下限, 量程上限, 单位(Id 或名称), 压力类型(G/A)。</summary>
    public static Const218APressureRange? ParsePressureRange(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',');
        if (fields.Length < 4) return null;
        if (!TryParseDouble(fields[0], out double lower) || !TryParseDouble(fields[1], out double upper))
            return null;

        int unitId = 0;
        PressureUnit? unit = null;
        if (TryResolvePressureUnit(fields[2], out int parsedUnitId, out PressureUnit? parsedUnit))
        {
            unitId = parsedUnitId;
            unit = parsedUnit;
        }

        Const218APressureType? type = ParsePressureType(fields[3]);
        if (type == null) return null;
        return new Const218APressureRange(lower, upper, unitId, unit, type.Value);
    }

    // ── 分辨率 ──

    /// <summary><c>PRESsure:RESolution?</c> 读取压力显示分辨率（4 或 5 位）。</summary>
    public async Task<int?> ReadResolutionAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("PRESsure:RESolution?", QueryTimeoutMs, ct).ConfigureAwait(false));
        return line != null && TryParseInt(line, out int digits) ? digits : null;
    }

    /// <summary><c>PRESsure:RESolution &lt;4|5&gt;</c> 设置压力显示分辨率。</summary>
    public async Task<bool> SetResolutionAsync(int digits, CancellationToken ct = default)
    {
        if (digits != 4 && digits != 5) return false;
        return await WriteCheckedAsync($"PRESsure:RESolution {digits}", ct).ConfigureAwait(false);
    }

    // ── 滤波 ──

    /// <summary><c>PRESsure:FILTer? &lt;0|1&gt;</c> 读取滤波设置；<paramref name="readAll"/> 为 true 时读全部四项。</summary>
    public async Task<Const218AFilterSettings?> ReadFilterAsync(bool readAll = false, CancellationToken ct = default)
    {
        string? raw = await QueryAsync($"PRESsure:FILTer? {(readAll ? 1 : 0)}", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseFilterSettings(raw, readAll);
    }

    /// <summary>
    /// 解析 <c>PRESsure:FILTer?</c> 应答：<c>0</c> 无滤波；<c>1,系数</c> 一阶；<c>2,窗口</c> 平均值；
    /// 全量读取时依次为 模式，一阶系数，平均窗口，去极值对。
    /// </summary>
    public static Const218AFilterSettings? ParseFilterSettings(string? raw, bool readAll = false)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length == 0 || !TryParseInt(fields[0], out int modeValue)) return null;
        if (!Enum.IsDefined(typeof(Const218AFilterMode), modeValue)) return null;

        var mode = (Const218AFilterMode)modeValue;
        double? coefficient = null;
        int? window = null;
        int? trimPairs = null;

        if (readAll)
        {
            if (fields.Length >= 2 && TryParseDouble(fields[1], out double parsedCoefficient) && parsedCoefficient > 0)
                coefficient = parsedCoefficient;
            if (fields.Length >= 3 && TryParseInt(fields[2], out int parsedWindow) && parsedWindow > 0)
                window = parsedWindow;
            if (fields.Length >= 4 && TryParseInt(fields[3], out int parsedTrim) && parsedTrim >= 0)
                trimPairs = parsedTrim;
        }
        else if (mode == Const218AFilterMode.FirstOrder)
        {
            if (fields.Length >= 2 && TryParseDouble(fields[1], out double parsedCoefficient))
                coefficient = parsedCoefficient;
        }
        else if (mode == Const218AFilterMode.Average)
        {
            if (fields.Length >= 2 && TryParseInt(fields[1], out int parsedWindow))
                window = parsedWindow;
        }

        return new Const218AFilterSettings(mode, coefficient, window, trimPairs);
    }

    /// <summary><c>PRESsure:FILTer</c> 设置滤波；参数越界时不发指令直接返回 false。</summary>
    public async Task<bool> SetFilterAsync(Const218AFilterSettings settings, CancellationToken ct = default)
    {
        if (settings == null) return false;
        string command;
        switch (settings.Mode)
        {
            case Const218AFilterMode.None:
                command = "PRESsure:FILTer 0";
                break;
            case Const218AFilterMode.FirstOrder:
                if (settings.FirstOrderCoefficient is not double coefficient
                    || !double.IsFinite(coefficient) || coefficient < 0.05 || coefficient > 1.0)
                    return false;
                command = $"PRESsure:FILTer 1,{FormatDouble(coefficient)}";
                break;
            case Const218AFilterMode.Average:
                if (settings.AverageWindowSize is not int windowSize || windowSize < 3 || windowSize > 10)
                    return false;
                int trimPairs = settings.AverageTrimPairs ?? 0;
                if (trimPairs < 0 || trimPairs > 4 || trimPairs > (windowSize - 1) / 2)
                    return false;
                command = $"PRESsure:FILTer 2,{windowSize},{trimPairs}";
                break;
            default:
                return false;
        }
        return await WriteCheckedAsync(command, ct).ConfigureAwait(false);
    }

    // ── 峰峰值 / 去皮 / 测量速率 ──

    /// <summary><c>PRESsure:PEAK?</c> 读取压力峰峰值（最小值, 最大值, 单位 Id）。</summary>
    public async Task<Const218APeakReading?> ReadPeakAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:PEAK?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParsePeakReading(raw);
    }

    /// <summary>解析 <c>PRESsure:PEAK?</c> 应答。</summary>
    public static Const218APeakReading? ParsePeakReading(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',');
        if (fields.Length < 3) return null;
        if (!TryParseDouble(fields[0], out double minimum) || !TryParseDouble(fields[1], out double maximum))
            return null;
        if (!TryParseInt(fields[2], out int unitId)) return null;
        return new Const218APeakReading(minimum, maximum, unitId, UnitFromId(unitId));
    }

    /// <summary><c>PRESsure:PEAK:RESEt</c> 复位压力峰峰值。</summary>
    public async Task<bool> ResetPeakAsync(CancellationToken ct = default)
        => await WriteCheckedAsync("PRESsure:PEAK:RESEt", ct).ConfigureAwait(false);

    /// <summary><c>PRESsure:TARE? 0</c> 读取去皮状态（是否启用, 去皮值, 单位 Id）。</summary>
    public async Task<Const218ATareState?> ReadTareAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:TARE? 0", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseTareState(raw);
    }

    /// <summary>解析 <c>PRESsure:TARE?</c> 应答。</summary>
    public static Const218ATareState? ParseTareState(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',');
        if (fields.Length < 3) return null;
        if (!TryParseInt(fields[0], out int enabled) || (enabled != 0 && enabled != 1)) return null;
        if (!TryParseDouble(fields[1], out double value)) return null;
        if (!TryParseInt(fields[2], out int unitId)) return null;
        return new Const218ATareState(enabled == 1, value, unitId, UnitFromId(unitId));
    }

    /// <summary><c>PRESsure:TARE &lt;0|1&gt;[,&lt;value&gt;[,&lt;unitId&gt;]]</c> 设置去皮。</summary>
    public async Task<bool> SetTareAsync(bool enabled, double? value = null, int? unitId = null, CancellationToken ct = default)
    {
        if (unitId.HasValue && !value.HasValue) return false;
        string command = $"PRESsure:TARE {(enabled ? 1 : 0)}";
        if (value.HasValue)
        {
            if (!double.IsFinite(value.Value)) return false;
            command += $",{FormatDouble(value.Value)}";
            if (unitId.HasValue) command += $",{unitId.Value}";
        }
        return await WriteCheckedAsync(command, ct).ConfigureAwait(false);
    }

    /// <summary><c>PRESsure:RATE?</c> 读取压力测量速率（工作模式, 时间秒数, 出数个数）。</summary>
    public async Task<Const218ARateSettings?> ReadRateAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:RATE?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseRateSettings(raw);
    }

    /// <summary>解析 <c>PRESsure:RATE?</c> 应答。</summary>
    public static Const218ARateSettings? ParseRateSettings(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 3) return null;
        if (!TryParseInt(fields[0], out int powerMode)
            || !TryParseInt(fields[1], out int seconds)
            || !TryParseInt(fields[2], out int samples))
            return null;
        return new Const218ARateSettings(powerMode, seconds, samples);
    }

    /// <summary><c>PRESsure:RATE &lt;mode&gt;,&lt;seconds&gt;,&lt;count&gt;</c> 设置压力测量速率。</summary>
    public async Task<bool> SetRateAsync(Const218ARateSettings settings, CancellationToken ct = default)
    {
        if (settings == null) return false;
        if (settings.PowerMode != Const218ARateSettings.NormalPowerMode
            && settings.PowerMode != Const218ARateSettings.LowPowerMode) return false;
        if (settings.Seconds <= 0 || settings.Samples <= 0) return false;
        return await WriteCheckedAsync(
            $"PRESsure:RATE {settings.PowerMode},{settings.Seconds},{settings.Samples}", ct).ConfigureAwait(false);
    }

    // ── 单位列表 / 自定义单位 ──

    /// <summary><c>PRESsure:UNITs? 0</c> 读取可显示压力单位 Id 列表。</summary>
    public Task<IReadOnlyList<int>?> ReadDisplayUnitIdsAsync(CancellationToken ct = default)
        => QueryIntListAsync("PRESsure:UNITs? 0", ct);

    /// <summary><c>PRESsure:UNITs? 1</c> 读取可显示压力单位名称列表。</summary>
    public Task<IReadOnlyList<string>?> ReadDisplayUnitNamesAsync(CancellationToken ct = default)
        => QueryNameListAsync("PRESsure:UNITs? 1", ct);

    /// <summary><c>PRESsure:UNITList? 0</c> 读取可配置压力单位 Id 列表。</summary>
    public Task<IReadOnlyList<int>?> ReadConfigurableUnitIdsAsync(CancellationToken ct = default)
        => QueryIntListAsync("PRESsure:UNITList? 0", ct);

    /// <summary><c>PRESsure:UNITList? 1</c> 读取可配置压力单位名称列表。</summary>
    public Task<IReadOnlyList<string>?> ReadConfigurableUnitNamesAsync(CancellationToken ct = default)
        => QueryNameListAsync("PRESsure:UNITList? 1", ct);

    /// <summary><c>PRESsure:ALLConfigUnits? 0</c> 读取所有可配置单位 Id。</summary>
    public Task<IReadOnlyList<int>?> ReadAllConfigurableUnitIdsAsync(CancellationToken ct = default)
        => QueryIntListAsync("PRESsure:ALLConfigUnits? 0", ct);

    /// <summary><c>PRESsure:ALLConfigUnits? 1</c> 读取所有可配置单位名称。</summary>
    public Task<IReadOnlyList<string>?> ReadAllConfigurableUnitNamesAsync(CancellationToken ct = default)
        => QueryNameListAsync("PRESsure:ALLConfigUnits? 1", ct);

    /// <summary><c>PRESsure:UNITList &lt;id,id,...&gt;</c> 设置可配置压力单位列表。</summary>
    public async Task<bool> SetConfigurableUnitListAsync(IEnumerable<int> unitIds, CancellationToken ct = default)
    {
        if (unitIds == null) return false;
        List<int> ids = unitIds.ToList();
        if (ids.Count == 0 || ids.Any(id => id <= 0)) return false;
        return await WriteCheckedAsync($"PRESsure:UNITList {string.Join(",", ids)}", ct).ConfigureAwait(false);
    }

    /// <summary><c>PRESsure:CUNIts?</c> 读取自定义单位（id;RefId;Coefficients;Name;DisplayName）。</summary>
    public async Task<Const218ACustomUnit?> ReadCustomUnitAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:CUNIts?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseCustomUnit(raw);
    }

    /// <summary>解析 <c>PRESsure:CUNIts?</c> 应答：id;RefId;Coefficients;Name;DisplayName。</summary>
    public static Const218ACustomUnit? ParseCustomUnit(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;

        // Name/DisplayName 里可能含逗号但按手册以分号分隔，至少 5 段
        string[] fields = line.Split(';').Select(x => x.Trim()).ToArray();
        if (fields.Length < 5) return null;
        if (!TryParseInt(fields[0], out int id) || !TryParseInt(fields[1], out int refId)) return null;
        if (!TryParseDouble(fields[2], out double coefficient)) return null;
        return new Const218ACustomUnit(id, refId, (float)coefficient, fields[3], fields[4]);
    }

    /// <summary><c>PRESsure:CUNIts</c> 设置自定义单位（Id 必须为 (-32767, 0) 的负整数）。</summary>
    public async Task<bool> SetCustomUnitAsync(Const218ACustomUnit unit, CancellationToken ct = default)
    {
        if (unit == null) return false;
        if (unit.Id >= 0 || unit.Id <= -32767) return false;
        if (unit.RefId == 0 || !float.IsFinite(unit.Coefficient)) return false;
        if (string.IsNullOrWhiteSpace(unit.Name) || string.IsNullOrWhiteSpace(unit.DisplayName)) return false;
        if (unit.Name.Contains(';') || unit.DisplayName.Contains(';')
            || unit.Name.Contains('\r') || unit.Name.Contains('\n')
            || unit.DisplayName.Contains('\r') || unit.DisplayName.Contains('\n'))
            return false;

        string command = string.Create(CultureInfo.InvariantCulture,
            $"PRESsure:CUNIts {unit.Id};{unit.RefId};{unit.Coefficient.ToString("R", CultureInfo.InvariantCulture)};{unit.Name};{unit.DisplayName}");
        return await WriteCheckedAsync(command, ct).ConfigureAwait(false);
    }

    /// <summary><c>PRESsure:CUNIts &lt;presetId&gt;</c> 从预置自定义单位列表中选择一个。</summary>
    public async Task<bool> SelectPresetCustomUnitAsync(int presetUnitId, CancellationToken ct = default)
    {
        if (presetUnitId <= 0) return false;
        return await WriteCheckedAsync($"PRESsure:CUNIts {presetUnitId}", ct).ConfigureAwait(false);
    }

    // ── 过压记录 / 校准提醒 ──

    /// <summary><c>PRESsure:DANGp?</c> 读取过压记录（每条：压力值 日期 时间，记录之间逗号分隔）。</summary>
    public async Task<IReadOnlyList<Const218AOverpressureRecord>?> ReadOverpressureRecordsAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:DANGp?", 800, ct).ConfigureAwait(false);
        return ParseOverpressureRecords(raw);
    }

    /// <summary>解析 <c>PRESsure:DANGp?</c> 应答。</summary>
    public static IReadOnlyList<Const218AOverpressureRecord>? ParseOverpressureRecords(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        if (line.Equals("NoOverload", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<Const218AOverpressureRecord>();

        var records = new List<Const218AOverpressureRecord>();
        foreach (string chunk in line.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = chunk.Trim();
            if (trimmed.Length == 0) continue;
            string[] tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            double? pressure = tokens.Length >= 1 && TryParseDouble(tokens[0], out double parsed) ? parsed : null;
            string date = tokens.Length >= 2 ? tokens[1] : string.Empty;
            string time = tokens.Length >= 3 ? tokens[2] : string.Empty;
            records.Add(new Const218AOverpressureRecord(pressure, date, time, trimmed));
        }
        return records;
    }

    /// <summary><c>PRESsure:CALWarnInfo?</c> 读取校准提醒信息。</summary>
    public async Task<Const218ACalibrationReminder?> ReadCalibrationReminderAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("PRESsure:CALWarnInfo?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseCalibrationReminder(raw);
    }

    /// <summary>解析 <c>PRESsure:CALWarnInfo?</c> 应答：是否开启, 提前提醒天数, 本次校准日期, 下次校准日期。</summary>
    public static Const218ACalibrationReminder? ParseCalibrationReminder(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        // 关闭校准备忘时仪表会返回空日期（实测 "0,30,,"），必须保留空字段位置。
        string[] fields = SplitFieldsPreserveEmpty(line, ',', ';');
        if (fields.Length < 2) return null;
        if (!TryParseInt(fields[0], out int enabled) || (enabled != 0 && enabled != 1)) return null;
        if (!TryParseInt(fields[1], out int advanceDays)) return null;
        string calibrationDate = fields.Length >= 3 ? fields[2].Trim().Trim('"') : string.Empty;
        string nextCalibrationDate = fields.Length >= 4 ? fields[3].Trim().Trim('"') : string.Empty;
        return new Const218ACalibrationReminder(enabled == 1, advanceDays, calibrationDate, nextCalibrationDate);
    }

    /// <summary><c>PRESsure:CALWarnInfo</c> 设置校准提醒（日期格式按仪表约定原样透传，不能含逗号）。</summary>
    public async Task<bool> SetCalibrationReminderAsync(
        bool enabled, int advanceDays, string calibrationDate, string nextCalibrationDate,
        CancellationToken ct = default)
    {
        if (advanceDays < 0) return false;
        if (!IsSafeDateToken(calibrationDate) || !IsSafeDateToken(nextCalibrationDate)) return false;
        return await WriteCheckedAsync(
            $"PRESsure:CALWarnInfo {(enabled ? 1 : 0)},{advanceDays},{calibrationDate.Trim()},{nextCalibrationDate.Trim()}",
            ct).ConfigureAwait(false);
    }

    /// <summary><c>PRESsure:CALInfo</c> 设置校准日期信息（日期格式按仪表约定原样透传，不能含逗号）。</summary>
    public async Task<bool> SetCalibrationInfoAsync(
        string calibrationDate, string nextCalibrationDate, CancellationToken ct = default)
    {
        if (!IsSafeDateToken(calibrationDate) || !IsSafeDateToken(nextCalibrationDate)) return false;
        return await WriteCheckedAsync(
            $"PRESsure:CALInfo {calibrationDate.Trim()},{nextCalibrationDate.Trim()}", ct).ConfigureAwait(false);
    }

    private static bool IsSafeDateToken(string? value)
        => !string.IsNullOrWhiteSpace(value) && !value.Contains(',') && !value.Any(char.IsControl);

    // ── 列表查询公共实现 ──

    private async Task<IReadOnlyList<int>?> QueryIntListAsync(string command, CancellationToken ct)
    {
        string? line = FirstLine(await QueryAsync(command, QueryTimeoutMs, ct).ConfigureAwait(false));
        if (line == null) return null;
        string[] tokens = line.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return null;
        var values = new List<int>(tokens.Length);
        foreach (string token in tokens)
        {
            if (!TryParseInt(token, out int value)) return null;
            values.Add(value);
        }
        return values;
    }

    private async Task<IReadOnlyList<string>?> QueryNameListAsync(string command, CancellationToken ct)
    {
        string? line = FirstLine(await QueryAsync(command, QueryTimeoutMs, ct).ConfigureAwait(false));
        if (line == null) return null;
        string[] tokens = line.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().Trim('"'))
            .Where(x => x.Length > 0)
            .ToArray();
        return tokens.Length == 0 ? null : tokens;
    }
}
