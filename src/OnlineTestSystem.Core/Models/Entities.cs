namespace OnlineTestSystem.Core.Models;

public class AppPassword
{
    public int Id { get; set; }
    public string PasswordValue { get; set; } = "123456";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public class VacuumModelSetting
{
    public int Id { get; set; }
    public string ModelName { get; set; } = "C3003-B3";
    public int LineNum { get; set; } = 1;

    public double OpenPowerHi { get; set; } = 800;
    public double OpenPowerLo { get; set; } = 0;
    public double QHi { get; set; } = 100;
    public double QLo { get; set; } = 0;
    public double EfficHi { get; set; } = 90;
    public double EfficLo { get; set; } = 10;
    public double P2Hi { get; set; } = 900;
    public double P2Lo { get; set; } = 0;
    public double VacuumHi { get; set; } = 50;
    public double VacuumLo { get; set; } = 0;
    public double P3Hi { get; set; } = 2000;
    public double P3Lo { get; set; } = 0;
    public double OpenCurHi { get; set; } = 10;
    public double OpenCurLo { get; set; } = 0;

    public double PHosize { get; set; } = 19;
    public double PHosize2 { get; set; } = 16;
    public double PHosize3 { get; set; } = 23;
    public double OpenHosize { get; set; } = 50;

    public int QTime { get; set; } = 5;
    public int EtaTime { get; set; } = 5;
    public int EtaTime2 { get; set; } = 10;
    public int EtaTime3 { get; set; } = 10;
    public int VacTime { get; set; } = 5;

    public double RotateVol { get; set; } = 220;
    /// <summary>true = L/s, false = m3/min</summary>
    public bool UnitIsLiterPerSec { get; set; } = true;
    public int NgTime { get; set; } = 2;

    // ── 随配方保存的流程/测量语义 ────────────────────────────────────────
    // 这些参数原先存在 AppRuntimeSettings，整站共用；不同产品换型时必须一起切换，
    // 否则会出现漏测、真空口径差 3 倍、低压产品功率差一倍等静默错数据。

    public bool EnableOpenTest { get; set; } = true;
    public bool EnableEta1Test { get; set; }
    public bool EnableEta2Test { get; set; }
    public bool EnableEta3Test { get; set; }
    public bool EnableVacTest { get; set; } = true;

    /// <summary>真空汇总是否沿用英文版 VB6 的「最大值 ÷3」口径。</summary>
    public bool LegacyDivideMaxHBy3 { get; set; } = true;

    /// <summary>低于该电压视为直流/低压回路，按 <see cref="DcSeriesMultiplier"/> 换算。</summary>
    public double DcVoltageThreshold { get; set; } = 60.0;
    public double DcSeriesMultiplier { get; set; } = 2.0;

    /// <summary>该机型是否启用条码；影响 SN 写入与重测判重。</summary>
    public bool UseBarcode { get; set; }

    // ── 随配方保存的标签设置 ─────────────────────────────────────────────
    // 打印机队列仍属于工位级配置，只有标签尺寸/自动打印跟产品走。

    public double LabelWidthMm { get; set; } = 60;
    public double LabelHeightMm { get; set; } = 40;
    public bool AutoPrintLabel { get; set; }

    /// <summary>
    /// 标定档绑定：空串表示按实测电压自动选择 Amend3a/Amend3b；
    /// 非空则固定使用指定标定档，适合不同产品需要不同夹具修正的产线。
    /// </summary>
    public string CalibrationProfileKey { get; set; } = string.Empty;

    public DateTime AddTime { get; set; } = DateTime.Now;
}

public class TestRecord
{
    public string RecId { get; set; } = string.Empty;
    public string Sn { get; set; } = "NA";
    public string ModelName { get; set; } = "NA";
    public int LineNum { get; set; } = 1;

    public double TestOpenPower { get; set; }
    public double TestQ { get; set; }
    public double TestOpenCurrent { get; set; }
    public int Rpm { get; set; }
    public double TestVacuum { get; set; }

    public double TestP2 { get; set; }
    public double TestEta { get; set; }
    public double TestP22 { get; set; }
    public double TestEta2 { get; set; }
    public double TestP3 { get; set; }
    public double TestEta3 { get; set; }
    public double ExportP { get; set; }
    public string ExportEta { get; set; } = "0";

    public string TestValue { get; set; } = "NG";
    public DateTime AddTime { get; set; } = DateTime.Now;

    public double TestPow1 { get; set; }
    public double TestPow2 { get; set; }
    public double TestPow3 { get; set; }
    public double TestCur1 { get; set; }
    public double TestCur2 { get; set; }
    public double TestCur3 { get; set; }
    public double TestQ1 { get; set; }
    public double TestQ2 { get; set; }
    public double TestQ3 { get; set; }
    public double TestVacuum1 { get; set; }
    public double TestVacuum2 { get; set; }
    public double TestVacuum3 { get; set; }

    public string Unit { get; set; } = "L/s";

    // ── 报告与追溯所需的现场快照 ────────────────────────────────────────
    // IEC 计算依赖温湿度与大气压，但此前只用于实时计算、从未落库；
    // 事后既无法复算也无法在报告里说明测试条件。以下四项随记录冻结。

    public double EnvTempC { get; set; }
    public double EnvHumiRh { get; set; }
    public double EnvPressureKpa { get; set; }

    /// <summary>测试当时的上下限 / 启用步骤 / 标定档快照（JSON）。空串表示旧数据无快照。</summary>
    public string SpecSnapshotJson { get; set; } = string.Empty;
}

public class CalibrationProfile
{
    public int Id { get; set; }
    /// <summary>"Amend3a" (>150V) or "Amend3b" (<=150V)</summary>
    public string ProfileKey { get; set; } = "Amend3a";
    public double KP2 { get; set; } = 1.0;
    public double KEta { get; set; } = 1.0;
    public double KOpenQ { get; set; } = 1.0;
    public double KOpenCur { get; set; } = 1.0;
    public double KOpenPow { get; set; } = 1.0;
    public double KShutH { get; set; } = 1.0;
    public double KRpm { get; set; } = 1.0;
    public double StandardVoltage { get; set; } = 220;
}

public class ShiftStatistics
{
    public int Id { get; set; }
    public string SerialNumber { get; set; } = "0";
    public int TotalNum { get; set; }
    public int OkNum { get; set; }
    public int NgNum { get; set; }
    public double OkPercent { get; set; }
    public bool UseSn { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public class AppRuntimeSettings
{
    /// <summary>
    /// 已迁移字段的弃用提示。挂到属性上是为了让新增读取点在编译期以 CS0618 暴露，
    /// 避免这些全局列重新被当作真源。
    /// </summary>
    internal const string LegacyGlobalFieldMessage =
        "自 v2 起随配方（VacuumModelSetting 同名字段）维护，此处未映射数据库，仅供旧调用兼容；" +
        "测试判定、报告、打印链路请读 VacuumModelSetting。";

    public int Id { get; set; }
    public string ActiveModelName { get; set; } = "C3003-B3";

    // ── 已迁移到配方（VacuumModelSetting）的字段 ────────────────────────
    // 自 v2 起，测试项组合 / 真空口径 / DC 缩放 / 条码开关 / 标签规格都随配方走：
    // 同一工位切换机型即可切换这些口径；旧属性不再映射数据库，仅避免旧调用立即断编译。
    // 运行时链路（TestEngine / 报告 / 打印）禁止再读这里——否则又会变成双真源。
    // 标记 Obsolete 是为了让新增的读取点在编译期暴露（CS0618），
    // 只有下面几处合法用途才允许 pragma 抑制：
    //   · ConfigPackage 导出为「旧包兼容字段」
    //   · 旧版本测试代码构造 AppRuntimeSettings

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool EnableOpenTest { get; set; } = true;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool EnableEta1Test { get; set; } = false;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool EnableEta2Test { get; set; } = false;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool EnableEta3Test { get; set; } = false;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool EnableVacTest { get; set; } = true;

    public string Com4I4D { get; set; } = "COM1";
    public string Com218A { get; set; } = "COM3";
    public string Com871XC { get; set; } = "COM2";
    public string ComDwsp { get; set; } = "COM4";

    /// <summary>
    /// 是否使用 Mock 仿真硬件。默认 false —— VB6 原程序直接打开真实串口，无模拟模式；
    /// 若默认开启，产线部署忘记关闭就会「测」出假数据。需要台架演示时在参数设置页手动勾选。
    /// </summary>
    public bool UseMockHardware { get; set; } = false;
    public bool EnableTempHumiSensor { get; set; } = false;
    public double DefaultTempC { get; set; } = 20.0;
    public double DefaultHumidityRh { get; set; } = 60.0;
    public double DefaultPressureKpa { get; set; } = 101.3;

    /// <summary>
    /// 兼容旧版英文版 GetAverageTestHPow 中 GetMaxValue/3 的行为。
    /// 英文版 VB6 是无条件 /3（frmMain.frm:2999-3001、3028-3031），故默认 true；
    /// 置 false 则取最大值本身（德语版口径），仅在明确需要时切换。
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool LegacyDivideMaxHBy3 { get; set; } = true;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public double DcVoltageThreshold { get; set; } = 60.0;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public double DcSeriesMultiplier { get; set; } = 2.0;
    public string Language { get; set; } = "en-US";

    // ── 报告与标签 ──────────────────────────────────────────────────────

    /// <summary>标签打印机名称（Windows 队列名）。空串表示打印时再选择。</summary>
    public string LabelPrinterName { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public double LabelWidthMm { get; set; } = 60;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public double LabelHeightMm { get; set; } = 40;
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    [Obsolete(LegacyGlobalFieldMessage, error: false)]
    public bool AutoPrintLabel { get; set; }

    // ── 设备运维 ────────────────────────────────────────────────────────

    /// <summary>串口掉线后是否自动重连（测试进行中不会重连，避免打断采样）。</summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>启动时若距上次备份超过 24 小时，自动备份一次数据库。</summary>
    public bool AutoBackup { get; set; } = true;

    /// <summary>备份保留份数，超出后删除最旧的。</summary>
    public int BackupRetention { get; set; } = 14;

    /// <summary>自动备份间隔小时数，默认 24 小时。</summary>
    public int BackupIntervalHours { get; set; } = 24;

    /// <summary>备份目录；空表示使用导出目录下的 Backup 子目录。相对路径按程序目录解析。</summary>
    public string BackupDirectory { get; set; } = string.Empty;

    // ── 账号与审计 ──────────────────────────────────────────────────────

    /// <summary>无操作多少分钟后锁定会话，敏感操作需重新登录。0 表示不锁定。</summary>
    public int SessionTimeoutMinutes { get; set; } = 15;

    /// <summary>审计记录保留天数；0 表示永久保留。清理前会更新锚定基线。</summary>
    public int AuditRetentionDays { get; set; }
}
