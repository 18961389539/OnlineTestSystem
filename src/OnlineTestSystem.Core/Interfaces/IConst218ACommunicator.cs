using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Interfaces;

/// <summary>
/// 康斯特 CONST218A 压力表完整 SCPI 通信能力（依据《ConST218A SCPI 指令集 V0.0.11》）。
/// 在引擎所需的 <see cref="IPressureMeter"/> 最小契约之上，覆盖手册的 IEEE488.2、压力、
/// 系统与数据管理四组指令；返回 null 表示无应答/无法解析，返回 bool 表示“指令已送达且错误队列无错误”。
/// </summary>
public interface IConst218ACommunicator : IPressureMeter
{
    // ── IEEE 488.2 共同指令 ──

    /// <summary><c>*CLS</c> 清除错误队列（无返回）。</summary>
    Task<bool> ClearStatusAsync(CancellationToken ct = default);

    /// <summary><c>*IDN?</c> 读取仪器标识（厂商、型号、序列号、产品 Id、软件版本）。</summary>
    Task<Const218ADeviceIdentity?> ReadIdentityAsync(CancellationToken ct = default);

    /// <summary><c>*RST</c> 主程序复位（先返回 OK，然后复位）。</summary>
    Task<bool> ResetDeviceAsync(CancellationToken ct = default);

    // ── 压力读取与单位 ──

    /// <summary><c>PRESsure? &lt;0|1|2&gt;</c> 按指定格式读取压力（及温度）。</summary>
    Task<Const218APressureReading?> ReadPressureDetailedAsync(
        Const218APressureReadMode mode = Const218APressureReadMode.ValueWithUnitId,
        CancellationToken ct = default);

    /// <summary><c>PRESsure:UNIT? 0</c> 读取当前压力单位 Id。</summary>
    Task<int?> ReadUnitIdAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNIT? 1</c> 读取当前压力单位名称。</summary>
    Task<string?> ReadUnitNameAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNIT? 2</c> 读取当前压力单位 Id 与名称。</summary>
    Task<Const218AUnitInfo?> ReadUnitInfoAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNIT &lt;Id&gt;</c> 按单位 Id 设置压力单位。</summary>
    Task<bool> SetUnitByIdAsync(int unitId, CancellationToken ct = default);

    /// <summary><c>PRESsure:UNIT &lt;Name&gt;</c> 按单位名称设置压力单位。</summary>
    Task<bool> SetUnitByNameAsync(string unitName, CancellationToken ct = default);

    /// <summary><c>PRESsure:UNIT:NEXT &lt;1|-1&gt;</c> 按压力单位列表向下(1)/向上(-1)切换。</summary>
    Task<bool> StepUnitAsync(int direction = 1, CancellationToken ct = default);

    /// <summary><c>PRESsure:PTYPe?</c> 读取表头表压/绝压类型。</summary>
    Task<Const218APressureType?> ReadPressureTypeAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:ONLine?</c> 查询压力模块是否在线。</summary>
    Task<bool?> ReadPressureModuleOnlineAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:RANGe? &lt;0|1&gt;</c> 读取压力量程（下限、上限、单位、表压/绝压类型）。</summary>
    Task<Const218APressureRange?> ReadPressureRangeAsync(bool useUnitName = false, CancellationToken ct = default);

    // ── 分辨率 / 滤波 / 峰峰值 / 去皮 / 测量速率 ──

    /// <summary><c>PRESsure:RESolution?</c> 读取压力显示分辨率（4 或 5 位）。</summary>
    Task<int?> ReadResolutionAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:RESolution &lt;4|5&gt;</c> 设置压力显示分辨率。</summary>
    Task<bool> SetResolutionAsync(int digits, CancellationToken ct = default);

    /// <summary><c>PRESsure:FILTer? &lt;0|1&gt;</c> 读取滤波设置（<paramref name="readAll"/> 为 true 时读全量四项）。</summary>
    Task<Const218AFilterSettings?> ReadFilterAsync(bool readAll = false, CancellationToken ct = default);

    /// <summary><c>PRESsure:FILTer</c> 设置滤波（无滤波 / 一阶滤波 / 平均值滤波）。</summary>
    Task<bool> SetFilterAsync(Const218AFilterSettings settings, CancellationToken ct = default);

    /// <summary><c>PRESsure:PEAK?</c> 读取压力峰峰值（最小值、最大值、单位 Id）。</summary>
    Task<Const218APeakReading?> ReadPeakAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:PEAK:RESEt</c> 复位压力峰峰值。</summary>
    Task<bool> ResetPeakAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:TARE? 0</c> 读取去皮状态（是否启用、去皮值、单位 Id）。</summary>
    Task<Const218ATareState?> ReadTareAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:TARE &lt;0|1&gt;[,&lt;value&gt;[,&lt;unitId&gt;]]</c> 设置去皮。</summary>
    Task<bool> SetTareAsync(bool enabled, double? value = null, int? unitId = null, CancellationToken ct = default);

    /// <summary><c>PRESsure:RATE?</c> 读取压力测量速率（工作模式、时间秒数、出数个数）。</summary>
    Task<Const218ARateSettings?> ReadRateAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:RATE &lt;mode&gt;,&lt;seconds&gt;,&lt;count&gt;</c> 设置压力测量速率。</summary>
    Task<bool> SetRateAsync(Const218ARateSettings settings, CancellationToken ct = default);

    // ── 单位列表 / 自定义单位 ──

    /// <summary><c>PRESsure:UNITs? 0</c> 读取可显示压力单位 Id 列表。</summary>
    Task<IReadOnlyList<int>?> ReadDisplayUnitIdsAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNITs? 1</c> 读取可显示压力单位名称列表。</summary>
    Task<IReadOnlyList<string>?> ReadDisplayUnitNamesAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNITList? 0</c> 读取可配置压力单位 Id 列表。</summary>
    Task<IReadOnlyList<int>?> ReadConfigurableUnitIdsAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNITList? 1</c> 读取可配置压力单位名称列表。</summary>
    Task<IReadOnlyList<string>?> ReadConfigurableUnitNamesAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:ALLConfigUnits? 0</c> 读取所有可配置单位 Id。</summary>
    Task<IReadOnlyList<int>?> ReadAllConfigurableUnitIdsAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:ALLConfigUnits? 1</c> 读取所有可配置单位名称。</summary>
    Task<IReadOnlyList<string>?> ReadAllConfigurableUnitNamesAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:UNITList &lt;id,id,...&gt;</c> 设置可配置压力单位列表。</summary>
    Task<bool> SetConfigurableUnitListAsync(IEnumerable<int> unitIds, CancellationToken ct = default);

    /// <summary><c>PRESsure:CUNIts?</c> 读取自定义压力单位。</summary>
    Task<Const218ACustomUnit?> ReadCustomUnitAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:CUNIts</c> 设置自定义压力单位（Id 必须为负整数）。</summary>
    Task<bool> SetCustomUnitAsync(Const218ACustomUnit unit, CancellationToken ct = default);

    /// <summary><c>PRESsure:CUNIts &lt;presetId&gt;</c> 从预置自定义单位列表中选择一个。</summary>
    Task<bool> SelectPresetCustomUnitAsync(int presetUnitId, CancellationToken ct = default);

    // ── 过压记录 / 校准提醒 ──

    /// <summary><c>PRESsure:DANGp?</c> 读取过压记录（压力值、日期、时间）。</summary>
    Task<IReadOnlyList<Const218AOverpressureRecord>?> ReadOverpressureRecordsAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:CALWarnInfo?</c> 读取校准提醒信息。</summary>
    Task<Const218ACalibrationReminder?> ReadCalibrationReminderAsync(CancellationToken ct = default);

    /// <summary><c>PRESsure:CALWarnInfo</c> 设置校准提醒信息（日期格式按仪表约定，原样透传）。</summary>
    Task<bool> SetCalibrationReminderAsync(
        bool enabled, int advanceDays, string calibrationDate, string nextCalibrationDate,
        CancellationToken ct = default);

    /// <summary><c>PRESsure:CALInfo</c> 设置校准日期信息（日期格式按仪表约定，原样透传）。</summary>
    Task<bool> SetCalibrationInfoAsync(string calibrationDate, string nextCalibrationDate, CancellationToken ct = default);

    // ── 系统指令 ──

    /// <summary><c>SYSTem:ERRor?</c> 读取并解析错误队列栈顶条目；无应答返回 null。</summary>
    Task<Const218AScpiError?> ReadErrorQueueAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:LOCK?</c> 查询锁屏状态。</summary>
    Task<bool?> ReadKeyLockedAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:LOCK &lt;0|1&gt;</c> 设置锁屏状态。</summary>
    Task<bool> SetKeyLockedAsync(bool locked, CancellationToken ct = default);

    /// <summary><c>SYSTem:VERSion? PM</c> 读取压力模块固件版本。</summary>
    Task<string?> ReadPressureModuleVersionAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:DATE?</c> 读取系统日期。</summary>
    Task<DateTime?> ReadDateAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:DATE &lt;y&gt;,&lt;M&gt;,&lt;d&gt;</c> 设置系统日期。</summary>
    Task<bool> SetDateAsync(DateTime date, CancellationToken ct = default);

    /// <summary><c>SYSTem:TIME?</c> 读取系统时间。</summary>
    Task<TimeSpan?> ReadTimeAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:TIME &lt;h&gt;,&lt;m&gt;,&lt;s&gt;</c> 设置系统时间。</summary>
    Task<bool> SetTimeAsync(TimeSpan time, CancellationToken ct = default);

    /// <summary><c>SYSTem:BACKlight:INFO?</c> 读取背光亮度与自动关背光时间。</summary>
    Task<Const218ABacklightSettings?> ReadBacklightSettingsAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:BACKlight:INFO &lt;brightness&gt;,&lt;autoOffSeconds&gt;</c> 设置背光配置。</summary>
    Task<bool> SetBacklightSettingsAsync(Const218ABacklightSettings settings, CancellationToken ct = default);

    /// <summary><c>SYSTem:BACKlight?</c> 读取背光是否打开。</summary>
    Task<bool?> ReadBacklightAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:BACKlight &lt;0|1&gt;</c> 打开/关闭背光。</summary>
    Task<bool> SetBacklightAsync(bool on, CancellationToken ct = default);

    /// <summary><c>SYSTem:AUTOpoweroff?</c> 读取自动关机配置。</summary>
    Task<Const218AAutoPowerOffSettings?> ReadAutoPowerOffAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:AUTOpoweroff &lt;0|1&gt;,&lt;seconds&gt;</c> 设置自动关机配置（60~432000 秒）。</summary>
    Task<bool> SetAutoPowerOffAsync(Const218AAutoPowerOffSettings settings, CancellationToken ct = default);

    /// <summary><c>SYSTem:BATTery:CAPacity?</c> 读取电池电压与电量格数。</summary>
    Task<Const218ABatteryCapacity?> ReadBatteryCapacityAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:BATTery:PERcent?</c> 读取电池电量百分比。</summary>
    Task<double?> ReadBatteryPercentAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:HOME?</c> 当前显示界面是否为主界面。</summary>
    Task<bool?> ReadOnHomeScreenAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:HOME</c> 返回主界面。</summary>
    Task<bool> GoHomeAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:TEMPerature:UNIT?</c> 读取系统温度单位。</summary>
    Task<Const218ATemperatureUnitInfo?> ReadTemperatureUnitAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:TEMPerature:UNIT &lt;id|name&gt;</c> 设置温度单位。</summary>
    Task<bool> SetTemperatureUnitAsync(Const218ATemperatureUnit unit, CancellationToken ct = default);

    /// <summary><c>SYSTem:RSCOmm?</c> 读取串口通讯参数。</summary>
    Task<Const218ASerialCommSettings?> ReadSerialCommSettingsAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:RSCOmm</c> 设置串口通讯参数（地址 1~112、数据位 7/8、停止位 1/2、校验 0/1/2）。</summary>
    Task<bool> SetSerialCommSettingsAsync(Const218ASerialCommSettings settings, CancellationToken ct = default);

    /// <summary><c>SYSTem:BLUEtooth &lt;0|1&gt;</c> 打开/关闭蓝牙。</summary>
    Task<bool> SetBluetoothAsync(bool on, CancellationToken ct = default);

    /// <summary><c>SYSTem:BLEInfo?</c> 读取蓝牙名称与 MAC 地址。</summary>
    Task<Const218ABluetoothInfo?> ReadBluetoothInfoAsync(CancellationToken ct = default);

    /// <summary><c>SYSTem:PSW:INFO &lt;password&gt;</c> 设置用户密码（4 位数字）。</summary>
    Task<bool> SetPasswordAsync(string password, CancellationToken ct = default);

    /// <summary><c>SYSTem:PSW:COMPare &lt;password&gt;</c> 比较密码（返回 1 正确 / 0 错误）。</summary>
    Task<bool?> ComparePasswordAsync(string password, CancellationToken ct = default);

    /// <summary><c>SYSTem:PSW:RESEt</c> 复位密码。</summary>
    Task<bool> ResetPasswordAsync(CancellationToken ct = default);

    // ── 数据管理（DATalogger）──

    /// <summary><c>DATalogger:TYPE?</c> 查询记录类型。</summary>
    Task<Const218ADataloggerType?> ReadDataloggerTypeAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:TYPE &lt;0|1&gt;</c> 设置记录类型。</summary>
    Task<bool> SetDataloggerTypeAsync(Const218ADataloggerType type, CancellationToken ct = default);

    /// <summary><c>DATalogger:SPACe?</c> 查询数据记录已占用空间百分比。</summary>
    Task<double?> ReadDataloggerUsedSpacePercentAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:SPACe &lt;password&gt;</c> 清除数据记录（默认用户密码 1234）。</summary>
    Task<bool> ClearDataloggerAsync(string password = "1234", CancellationToken ct = default);

    /// <summary><c>DATalogger:FILE?</c> 获取记录文件索引（起始、尾后、最大数量）。</summary>
    Task<Const218ADataloggerFileRange?> ReadDataloggerFileRangeAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:FILEinfo? &lt;index&gt;</c> 获取指定记录文件的头信息（17 个字段）。</summary>
    Task<Const218ADataloggerFileInfo?> ReadDataloggerFileInfoAsync(int index, CancellationToken ct = default);

    /// <summary><c>DATalogger:FILEsize? &lt;index&gt;</c> 获取指定记录文件大小。</summary>
    Task<long?> ReadDataloggerFileSizeAsync(int index, CancellationToken ct = default);

    /// <summary><c>DATalogger:RUN?</c> 查询数据记录是否运行中。</summary>
    Task<bool?> ReadDataloggerRunningAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:RUN &lt;0|1&gt;</c> 开始/停止数据记录。</summary>
    Task<bool> SetDataloggerRunningAsync(bool running, CancellationToken ct = default);

    /// <summary><c>DATalogger:INTErval?</c> 查询记录时间间隔（秒）。</summary>
    Task<double?> ReadDataloggerIntervalAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:INTErval &lt;seconds&gt;</c> 设置记录时间间隔（0.1~99999 秒）。</summary>
    Task<bool> SetDataloggerIntervalAsync(double seconds, CancellationToken ct = default);

    /// <summary><c>DATalogger:INFO?</c> 查询记录总览信息。</summary>
    Task<Const218ADataloggerInfo?> ReadDataloggerInfoAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:LISTinfo? &lt;start&gt;,&lt;end&gt;</c> 获取指定范围记录文件的头信息列表。</summary>
    Task<IReadOnlyList<Const218ADataloggerFileInfo>?> ReadDataloggerFileListAsync(
        int startIndex, int endIndex, CancellationToken ct = default);

    /// <summary><c>DATalogger:FILeDATa? &lt;index&gt;,&lt;address&gt;,&lt;length&gt;</c> 读取原始 base64 文本。</summary>
    Task<string?> ReadDataloggerFileDataRawAsync(int index, long address, int length, CancellationToken ct = default);

    /// <summary><c>DATalogger:FILeDATa?</c> 读取并解码为字节（base64 解码失败返回 null）。</summary>
    Task<byte[]?> ReadDataloggerFileDataAsync(int index, long address, int length, CancellationToken ct = default);

    /// <summary><c>DATalogger:FILeName &lt;name&gt;</c> 设置当前启动的记录文件名称。</summary>
    Task<bool> SetDataloggerFileNameAsync(string fileName, CancellationToken ct = default);

    /// <summary><c>DATalogger:OVERride?</c> 查询满即覆写功能是否开启。</summary>
    Task<bool?> ReadDataloggerOverrideAsync(CancellationToken ct = default);

    /// <summary><c>DATalogger:OVERride &lt;0|1&gt;</c> 设置满即覆写功能。</summary>
    Task<bool> SetDataloggerOverrideAsync(bool overwrite, CancellationToken ct = default);
}
