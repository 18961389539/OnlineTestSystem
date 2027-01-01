using System.Globalization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Hardware.Drivers;

// 手册 1.3 系统指令：锁屏/版本/日期时间/背光/自动关机/电池/主界面/温度单位/串口参数/蓝牙/密码。
public sealed partial class Const218APressureMeter
{
    private static readonly char[] ListSeparators = { ',', ';' };

    // ── 锁屏 / 版本 ──

    /// <summary><c>SYSTem:LOCK?</c> 查询锁屏状态（0 不锁屏 / 1 锁屏）。</summary>
    public async Task<bool?> ReadKeyLockedAsync(CancellationToken ct = default)
        => ParseBoolFlag(await QueryAsync("SYSTem:LOCK?", QueryTimeoutMs, ct).ConfigureAwait(false));

    /// <summary><c>SYSTem:LOCK &lt;0|1&gt;</c> 设置锁屏状态。</summary>
    public async Task<bool> SetKeyLockedAsync(bool locked, CancellationToken ct = default)
        => await WriteCheckedAsync($"SYSTem:LOCK {(locked ? 1 : 0)}", ct).ConfigureAwait(false);

    /// <summary><c>SYSTem:VERSion? PM</c> 读取压力模块固件版本。</summary>
    public async Task<string?> ReadPressureModuleVersionAsync(CancellationToken ct = default)
    {
        string? pm = FirstLine(await QueryAsync("SYSTem:VERSion? PM", QueryTimeoutMs, ct).ConfigureAwait(false));
        if (pm != null) return pm;

        // 部分固件（实测 DPG V4.0.2.21）不接受 PM 参数，但无参查询同时返回主程序与压力模块版本。
        string? combined = FirstLine(await QueryAsync("SYSTem:VERSion?", QueryTimeoutMs, ct).ConfigureAwait(false));
        if (combined == null) return null;
        string[] parts = combined.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2 ? parts[^1] : combined;
    }

    // ── 日期 / 时间 ──

    /// <summary><c>SYSTem:DATE?</c> 读取系统日期（仪表格式 yyyy,MM,dd）。</summary>
    public async Task<DateTime?> ReadDateAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:DATE?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseDateResponse(raw);
    }

    /// <summary>解析 <c>SYSTem:DATE?</c> 应答；兼容逗号/短横/斜杠分隔。</summary>
    public static DateTime? ParseDateResponse(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = line.Split(new[] { ',', '-', '/', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 3) return null;
        if (!TryParseInt(fields[0], out int year)
            || !TryParseInt(fields[1], out int month)
            || !TryParseInt(fields[2], out int day))
            return null;
        if (year is < 1 or > 9999) return null;
        try
        {
            return new DateTime(year, month, day);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary><c>SYSTem:DATE &lt;y&gt;,&lt;M&gt;,&lt;d&gt;</c> 设置系统日期。</summary>
    public async Task<bool> SetDateAsync(DateTime date, CancellationToken ct = default)
    {
        if (date.Year is < 1 or > 9999) return false;
        string command = string.Create(CultureInfo.InvariantCulture,
            $"SYSTem:DATE {date.Year:0000},{date.Month:00},{date.Day:00}");
        return await WriteCheckedAsync(command, ct).ConfigureAwait(false);
    }

    /// <summary><c>SYSTem:TIME?</c> 读取系统时间（仪表格式 HH,mm,ss）。</summary>
    public async Task<TimeSpan?> ReadTimeAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:TIME?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseTimeResponse(raw);
    }

    /// <summary>解析 <c>SYSTem:TIME?</c> 应答。</summary>
    public static TimeSpan? ParseTimeResponse(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = line.Split(new[] { ',', ':', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 3) return null;
        if (!TryParseInt(fields[0], out int hours)
            || !TryParseInt(fields[1], out int minutes)
            || !TryParseInt(fields[2], out int seconds))
            return null;
        if (hours is < 0 or > 23 || minutes is < 0 or > 59 || seconds is < 0 or > 59) return null;
        return new TimeSpan(hours, minutes, seconds);
    }

    /// <summary><c>SYSTem:TIME &lt;h&gt;,&lt;m&gt;,&lt;s&gt;</c> 设置系统时间。</summary>
    public async Task<bool> SetTimeAsync(TimeSpan time, CancellationToken ct = default)
    {
        if (time < TimeSpan.Zero || time >= TimeSpan.FromDays(1)) return false;
        int hours = (int)time.TotalHours;
        string command = string.Create(CultureInfo.InvariantCulture,
            $"SYSTem:TIME {hours:00},{time.Minutes:00},{time.Seconds:00}");
        return await WriteCheckedAsync(command, ct).ConfigureAwait(false);
    }

    // ── 背光 / 自动关机 ──

    /// <summary><c>SYSTem:BACKlight:INFO?</c> 读取背光亮度百分比与自动关背光时间（秒）。</summary>
    public async Task<Const218ABacklightSettings?> ReadBacklightSettingsAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:BACKlight:INFO?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseBacklightSettings(raw);
    }

    /// <summary>解析 <c>SYSTem:BACKlight:INFO?</c> 应答。</summary>
    public static Const218ABacklightSettings? ParseBacklightSettings(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 2
            || !TryParseInt(fields[0], out int brightness)
            || !TryParseInt(fields[1], out int autoOffSeconds))
            return null;
        return new Const218ABacklightSettings(brightness, autoOffSeconds);
    }

    /// <summary><c>SYSTem:BACKlight:INFO &lt;brightness&gt;,&lt;autoOffSeconds&gt;</c> 设置背光配置。</summary>
    public async Task<bool> SetBacklightSettingsAsync(Const218ABacklightSettings settings, CancellationToken ct = default)
    {
        if (settings == null) return false;
        if (settings.BrightnessPercent is < 0 or > 100) return false;
        if (settings.AutoOffSeconds is < 0 or > 600) return false;
        return await WriteCheckedAsync(
            $"SYSTem:BACKlight:INFO {settings.BrightnessPercent},{settings.AutoOffSeconds}", ct).ConfigureAwait(false);
    }

    /// <summary><c>SYSTem:BACKlight?</c> 读取背光是否打开。</summary>
    public async Task<bool?> ReadBacklightAsync(CancellationToken ct = default)
        => ParseBoolFlag(await QueryAsync("SYSTem:BACKlight?", QueryTimeoutMs, ct).ConfigureAwait(false));

    /// <summary><c>SYSTem:BACKlight &lt;0|1&gt;</c> 打开/关闭背光。</summary>
    public async Task<bool> SetBacklightAsync(bool on, CancellationToken ct = default)
        => await WriteCheckedAsync($"SYSTem:BACKlight {(on ? 1 : 0)}", ct).ConfigureAwait(false);

    /// <summary><c>SYSTem:AUTOpoweroff?</c> 读取自动关机配置（是否启用、自动关机时间秒）。</summary>
    public async Task<Const218AAutoPowerOffSettings?> ReadAutoPowerOffAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:AUTOpoweroff?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseAutoPowerOffSettings(raw);
    }

    /// <summary>解析 <c>SYSTem:AUTOpoweroff?</c> 应答。</summary>
    public static Const218AAutoPowerOffSettings? ParseAutoPowerOffSettings(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 2
            || !TryParseInt(fields[0], out int enabled) || (enabled != 0 && enabled != 1)
            || !TryParseInt(fields[1], out int seconds))
            return null;
        return new Const218AAutoPowerOffSettings(enabled == 1, seconds);
    }

    /// <summary><c>SYSTem:AUTOpoweroff &lt;0|1&gt;,&lt;seconds&gt;</c> 设置自动关机（60~432000 秒）。</summary>
    public async Task<bool> SetAutoPowerOffAsync(Const218AAutoPowerOffSettings settings, CancellationToken ct = default)
    {
        if (settings == null) return false;
        if (settings.Seconds is < 60 or > 432000) return false;
        return await WriteCheckedAsync(
            $"SYSTem:AUTOpoweroff {(settings.Enabled ? 1 : 0)},{settings.Seconds}", ct).ConfigureAwait(false);
    }

    // ── 电池 ──

    /// <summary><c>SYSTem:BATTery:CAPacity?</c> 读取电池电压（V）与电量格数（0~4）。</summary>
    public async Task<Const218ABatteryCapacity?> ReadBatteryCapacityAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:BATTery:CAPacity?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseBatteryCapacity(raw);
    }

    /// <summary>解析 <c>SYSTem:BATTery:CAPacity?</c> 应答。</summary>
    public static Const218ABatteryCapacity? ParseBatteryCapacity(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 2 || !TryParseDouble(fields[0], out double voltage)) return null;
        // 手册：值 2 为电量格数（0~4 格）；若固件带单位后缀（如 "4格"），只取前导整数部分
        string barsText = fields[1].TrimStart('+');
        int cut = 0;
        while (cut < barsText.Length && char.IsAsciiDigit(barsText[cut])) cut++;
        if (cut == 0 || !TryParseInt(barsText[..cut], out int bars)) return null;
        return new Const218ABatteryCapacity(voltage, bars);
    }

    /// <summary><c>SYSTem:BATTery:PERcent?</c> 读取电池电量百分比。</summary>
    public async Task<double?> ReadBatteryPercentAsync(CancellationToken ct = default)
    {
        string? line = FirstLine(await QueryAsync("SYSTem:BATTery:PERcent?", QueryTimeoutMs, ct).ConfigureAwait(false));
        if (line == null) return null;
        return TryParseDouble(line.TrimEnd('%').Trim(), out double percent) ? percent : null;
    }

    // ── 主界面 / 温度单位 ──

    /// <summary><c>SYSTem:HOME?</c> 当前显示界面是否为主界面。</summary>
    public async Task<bool?> ReadOnHomeScreenAsync(CancellationToken ct = default)
        => ParseBoolFlag(await QueryAsync("SYSTem:HOME?", QueryTimeoutMs, ct).ConfigureAwait(false));

    /// <summary><c>SYSTem:HOME</c> 返回主界面。</summary>
    public async Task<bool> GoHomeAsync(CancellationToken ct = default)
        => await WriteCheckedAsync("SYSTem:HOME", ct).ConfigureAwait(false);

    /// <summary><c>SYSTem:TEMPerature:UNIT?</c> 读取温度单位（Id 与名称）。</summary>
    public async Task<Const218ATemperatureUnitInfo?> ReadTemperatureUnitAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:TEMPerature:UNIT?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseTemperatureUnitInfo(raw);
    }

    /// <summary>解析 <c>SYSTem:TEMPerature:UNIT?</c> 应答。</summary>
    public static Const218ATemperatureUnitInfo? ParseTemperatureUnitInfo(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ListSeparators);
        if (fields.Length == 0) return null;

        int? unitId = TryParseInt(fields[0], out int parsedId) ? parsedId : null;
        string? unitName = fields.Length >= 2
            ? fields[1].Trim('"')
            : (unitId == null ? line.Trim('"') : TemperatureUnitName(unitId.Value));
        return new Const218ATemperatureUnitInfo(unitId, unitName);
    }

    private static string? TemperatureUnitName(int unitId) => unitId switch
    {
        (int)Const218ATemperatureUnit.Celsius => "°C",
        (int)Const218ATemperatureUnit.Fahrenheit => "°F",
        _ => null
    };

    /// <summary><c>SYSTem:TEMPerature:UNIT &lt;id|name&gt;</c> 设置温度单位（°C 1001 / °F 1002）。</summary>
    public async Task<bool> SetTemperatureUnitAsync(Const218ATemperatureUnit unit, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(unit)) return false;
        return await WriteCheckedAsync($"SYSTem:TEMPerature:UNIT {(int)unit}", ct).ConfigureAwait(false);
    }

    // ── 串口通讯参数 ──

    /// <summary><c>SYSTem:RSCOmm?</c> 读取串口通讯参数（地址, 波特率, 数据位, 停止位, 校验）。</summary>
    public async Task<Const218ASerialCommSettings?> ReadSerialCommSettingsAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:RSCOmm?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseSerialCommSettings(raw);
    }

    /// <summary>解析 <c>SYSTem:RSCOmm?</c> 应答。</summary>
    public static Const218ASerialCommSettings? ParseSerialCommSettings(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = SplitFields(line, ',', ';');
        if (fields.Length < 5) return null;
        if (!TryParseInt(fields[0], out int address)
            || !TryParseInt(fields[1], out int baudRate)
            || !TryParseInt(fields[2], out int dataBits)
            || !TryParseInt(fields[3], out int stopBits)
            || !TryParseInt(fields[4], out int parity))
            return null;
        return new Const218ASerialCommSettings(address, baudRate, dataBits, stopBits, parity);
    }

    /// <summary><c>SYSTem:RSCOmm</c> 设置串口通讯参数；手册规定范围：地址 1~112、数据位 7/8、停止位 1/2、校验 0/1/2。</summary>
    public async Task<bool> SetSerialCommSettingsAsync(Const218ASerialCommSettings settings, CancellationToken ct = default)
    {
        if (settings == null) return false;
        if (settings.Address is < 1 or > 112) return false;
        if (settings.BaudRate <= 0) return false;
        if (settings.DataBits is not (7 or 8)) return false;
        if (settings.StopBits is not (1 or 2)) return false;
        if (settings.Parity is < 0 or > 2) return false;
        return await WriteCheckedAsync(
            $"SYSTem:RSCOmm {settings.Address},{settings.BaudRate},{settings.DataBits},{settings.StopBits},{settings.Parity}",
            ct).ConfigureAwait(false);
    }

    // ── 蓝牙 ──

    /// <summary><c>SYSTem:BLUEtooth &lt;0|1&gt;</c> 打开/关闭蓝牙。</summary>
    public async Task<bool> SetBluetoothAsync(bool on, CancellationToken ct = default)
        => await WriteCheckedAsync($"SYSTem:BLUEtooth {(on ? 1 : 0)}", ct).ConfigureAwait(false);

    /// <summary><c>SYSTem:BLEInfo?</c> 读取蓝牙名称与 MAC 地址。</summary>
    public async Task<Const218ABluetoothInfo?> ReadBluetoothInfoAsync(CancellationToken ct = default)
    {
        string? raw = await QueryAsync("SYSTem:BLEInfo?", QueryTimeoutMs, ct).ConfigureAwait(false);
        return ParseBluetoothInfo(raw);
    }

    /// <summary>解析 <c>SYSTem:BLEInfo?</c> 应答：蓝牙名称, MAC 地址。</summary>
    public static Const218ABluetoothInfo? ParseBluetoothInfo(string? raw)
    {
        string? line = FirstLine(raw);
        if (line == null) return null;
        string[] fields = line.Split(',').Select(x => x.Trim().Trim('"')).ToArray();
        if (fields.Length < 2) return null;
        return new Const218ABluetoothInfo(string.Join(",", fields[..^1]), fields[^1]);
    }

    // ── 密码 ──

    private static bool IsFourDigitPassword(string? password)
        => password is { Length: 4 } && password.All(char.IsAsciiDigit);

    /// <summary><c>SYSTem:PSW:INFO &lt;password&gt;</c> 设置用户密码（4 位数字）。</summary>
    public async Task<bool> SetPasswordAsync(string password, CancellationToken ct = default)
    {
        if (!IsFourDigitPassword(password)) return false;
        return await WriteCheckedAsync($"SYSTem:PSW:INFO {password}", ct).ConfigureAwait(false);
    }

    /// <summary><c>SYSTem:PSW:COMPare &lt;password&gt;</c> 比较密码（0 错误 / 1 正确）。</summary>
    public async Task<bool?> ComparePasswordAsync(string password, CancellationToken ct = default)
    {
        if (!IsFourDigitPassword(password)) return null;
        return ParseBoolFlag(await QueryAsync($"SYSTem:PSW:COMPare {password}", QueryTimeoutMs, ct).ConfigureAwait(false));
    }

    /// <summary><c>SYSTem:PSW:RESEt</c> 复位密码。</summary>
    public async Task<bool> ResetPasswordAsync(CancellationToken ct = default)
        => await WriteCheckedAsync("SYSTem:PSW:RESEt", ct).ConfigureAwait(false);
}
