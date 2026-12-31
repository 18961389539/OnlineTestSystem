using System.Globalization;

namespace OnlineTestSystem.Core.Models;

// 本文件是康斯特 CONST218A 压力表 SCPI 通信库（《ConST218A SCPI 指令集 V0.0.11》）的强类型模型。
// 除压力读数外，其余指令的应答格式手册只给了字段顺序、未给样例，解析器一律按字段顺序做宽松解析，
// 拿不准的字段保留原始文本，避免一个字段格式差异让整个应答被丢弃。

/// <summary><c>PRESsure? &lt;Numeric&gt;</c> 的读取格式。</summary>
public enum Const218APressureReadMode
{
    /// <summary>0：压力值 + 单位 Id。</summary>
    ValueWithUnitId = 0,
    /// <summary>1：压力值 + 单位名称。</summary>
    ValueWithUnitName = 1,
    /// <summary>2：压力值 + 单位 Id + 温度 + 温度单位 Id。</summary>
    ValueWithUnitIdAndTemperature = 2
}

/// <summary>一次压力读取的结果；<see cref="Value"/> 保留仪表返回的带符号原值（真空为负）。</summary>
public sealed record Const218APressureReading(
    double Value,
    int? UnitId = null,
    PressureUnit? Unit = null,
    double? Temperature = null,
    int? TemperatureUnitId = null);

/// <summary>表头压力类型（<c>PRESsure:PTYPe?</c>）。</summary>
public enum Const218APressureType
{
    /// <summary>G：表压。</summary>
    Gauge,
    /// <summary>A：绝压。</summary>
    Absolute
}

/// <summary>压力量程（<c>PRESsure:RANGe?</c>）。</summary>
public sealed record Const218APressureRange(
    double Lower,
    double Upper,
    int UnitId,
    PressureUnit? Unit,
    Const218APressureType Type);

/// <summary>当前压力单位信息（<c>PRESsure:UNIT?</c>）。</summary>
public sealed record Const218AUnitInfo(int? UnitId, string? UnitName);

/// <summary>压力滤波模式（<c>PRESsure:FILTer</c>）。</summary>
public enum Const218AFilterMode
{
    None = 0,
    FirstOrder = 1,
    Average = 2
}

/// <summary>压力滤波设置。一阶滤波系数范围 0.05~1；平均值滤波窗口 3~10、去极值对数 0~4 且不超过 (窗口-1)/2。</summary>
public sealed record Const218AFilterSettings(
    Const218AFilterMode Mode,
    double? FirstOrderCoefficient = null,
    int? AverageWindowSize = null,
    int? AverageTrimPairs = null);

/// <summary>压力峰峰值（<c>PRESsure:PEAK?</c>）：最小值, 最大值, 单位 Id。</summary>
public sealed record Const218APeakReading(double Minimum, double Maximum, int UnitId, PressureUnit? Unit = null);

/// <summary>去皮状态（<c>PRESsure:TARE?</c>）：是否启用, 去皮值, 单位 Id。</summary>
public sealed record Const218ATareState(bool Enabled, double Value, int UnitId, PressureUnit? Unit = null);

/// <summary>压力测量速率（<c>PRESsure:RATE</c>）：工作模式（1 正常功耗 / 2 低功耗）、时间（秒）、出数个数。</summary>
public sealed record Const218ARateSettings(int PowerMode, int Seconds, int Samples)
{
    public const int NormalPowerMode = 1;
    public const int LowPowerMode = 2;
}

/// <summary>自定义压力单位（<c>PRESsure:CUNIts?</c>）。</summary>
public sealed record Const218ACustomUnit(int Id, int RefId, float Coefficient, string Name, string DisplayName);

/// <summary>一条过压记录（<c>PRESsure:DANGp?</c>：压力值 日期 时间）。</summary>
public sealed record Const218AOverpressureRecord(double? Pressure, string Date, string Time, string Raw);

/// <summary>仪表校准提醒信息（<c>PRESsure:CALWarnInfo?</c>）。</summary>
public sealed record Const218ACalibrationReminder(
    bool Enabled,
    int AdvanceDays,
    string CalibrationDate,
    string NextCalibrationDate);

/// <summary>仪器标识（<c>*IDN?</c>）：厂商、型号、序列号、产品 Id、软件版本。</summary>
public sealed record Const218ADeviceIdentity(
    string Manufacturer,
    string Model,
    string SerialNumber,
    string ProductId,
    string? SoftwareVersion,
    string Raw);

/// <summary>SCPI 错误队列条目（<c>SYSTem:ERRor?</c>）。</summary>
public sealed record Const218AScpiError(int Code, string Message, string Raw)
{
    public bool IsNoError => Code == 0;
}

/// <summary><c>SYSTem:VERSion?</c> 可选参数。</summary>
public enum Const218AVersionTarget
{
    /// <summary>APP 主程序版本（无参时的默认值）。</summary>
    Application,
    /// <summary>PM 压力模块固件版本。</summary>
    PressureModule
}

/// <summary>背光配置（<c>SYSTem:BACKlight:INFO</c>）：亮度百分比、自动关背光时间（秒，0 表示不自动关闭）。</summary>
public sealed record Const218ABacklightSettings(int BrightnessPercent, int AutoOffSeconds);

/// <summary>自动关机配置（<c>SYSTem:AUTOpoweroff</c>）：是否启用、自动关机时间（60~432000 秒）。</summary>
public sealed record Const218AAutoPowerOffSettings(bool Enabled, int Seconds);

/// <summary>电池容量（<c>SYSTem:BATTery:CAPacity?</c>）：电压（V）、电量格数 0~4。</summary>
public sealed record Const218ABatteryCapacity(double Voltage, int Bars);

/// <summary>仪表温度单位（<c>SYSTem:TEMPerature:UNIT</c>）。</summary>
public enum Const218ATemperatureUnit
{
    Celsius = 1001,
    Fahrenheit = 1002
}

/// <summary>温度单位查询结果（<c>SYSTem:TEMPerature:UNIT?</c>）：Id 与名称。</summary>
public sealed record Const218ATemperatureUnitInfo(int? UnitId, string? UnitName);

/// <summary>串口通讯参数（<c>SYSTem:RSCOmm</c>）：地址 1~112、波特率、数据位、停止位、校验（0 无 / 1 奇 / 2 偶）。</summary>
public sealed record Const218ASerialCommSettings(int Address, int BaudRate, int DataBits, int StopBits, int Parity);

/// <summary>蓝牙名称与 MAC 地址（<c>SYSTem:BLEInfo?</c>）。</summary>
public sealed record Const218ABluetoothInfo(string Name, string MacAddress);

/// <summary>数据记录类型（<c>DATalogger:TYPE</c>）。</summary>
public enum Const218ADataloggerType
{
    Pressure = 0,
    PressureAndTemperature = 1
}

/// <summary>记录文件索引（<c>DATalogger:FILE?</c>）：起始下标、尾后下标、文件最大数量。</summary>
public sealed record Const218ADataloggerFileRange(int FirstIndex, int EndIndexExclusive, int MaxFileCount);

/// <summary>数据记录总览（<c>DATalogger:INFO?</c>）。</summary>
public sealed record Const218ADataloggerInfo(
    double IntervalSeconds,
    int Type,
    double UsedSpacePercent,
    int FirstFileIndex,
    int EndIndexExclusive,
    int MaxFileCount);

/// <summary>
/// 单个记录文件的头信息（<c>DATalogger:FILEinfo?</c> 的 17 个字段）。
/// 手册只规定字段顺序，不保证各字段一定可解析为数字，因此保留 <see cref="Fields"/> 原始列表，
/// 强类型属性按位做宽松转换，解析失败返回 null。
/// </summary>
public sealed class Const218ADataloggerFileInfo
{
    public Const218ADataloggerFileInfo(int index, IReadOnlyList<string> fields)
    {
        Index = index;
        Fields = fields;
    }

    /// <summary>文件下标（LISTinfo 时为起始下标 + 偏移）。</summary>
    public int Index { get; }
    public IReadOnlyList<string> Fields { get; }

    /// <summary>按手册 1 起始序号取原始字段文本。</summary>
    public string? Field(int position)
        => position >= 1 && position <= Fields.Count ? Fields[position - 1].Trim() : null;

    /// <summary>1：记录设置版本号。</summary>
    public int? SettingsVersion => TryInt(1);
    /// <summary>2：记录日期（YYYYMMDD）。</summary>
    public string? Date => Field(2);
    /// <summary>3：记录时间（HHMMSS）。</summary>
    public string? Time => Field(3);
    /// <summary>4：记录总时间（秒；0 表示无限制记录）。</summary>
    public long? TotalDurationSeconds => TryLong(4);
    /// <summary>5：记录间隔（ms）。</summary>
    public int? IntervalMs => TryInt(5);
    /// <summary>6：一个记录项目所占大小（字节）。</summary>
    public int? ItemSizeBytes => TryInt(6);
    /// <summary>7：压力单位 id。</summary>
    public int? PressureUnitId => TryInt(7);
    /// <summary>8：字符串描述存储的内容信息。</summary>
    public string? Description => Field(8);
    /// <summary>9：记录文件夹下的起始文件。</summary>
    public int? FirstFileIndex => TryInt(9);
    /// <summary>10：记录文件夹下的尾后文件（不存在）。</summary>
    public int? EndFileIndex => TryInt(10);
    /// <summary>11：guid。</summary>
    public string? Guid => Field(11);
    /// <summary>12：温度单位 id（不记录温度时为 0）。</summary>
    public int? TemperatureUnitId => TryInt(12);
    /// <summary>13：记录文件名。</summary>
    public string? FileName => Field(13);
    /// <summary>14：压力类型。</summary>
    public string? PressureType => Field(14);
    /// <summary>15：文件大小。</summary>
    public long? FileSizeBytes => TryLong(15);
    /// <summary>16：修约位数。</summary>
    public int? RoundingDigits => TryInt(16);
    /// <summary>17：记录数据偏移地址。</summary>
    public long? DataOffsetAddress => TryLong(17);

    private int? TryInt(int position)
    {
        string? text = Field(position);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
    }

    private long? TryLong(int position)
    {
        string? text = Field(position);
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : null;
    }
}
