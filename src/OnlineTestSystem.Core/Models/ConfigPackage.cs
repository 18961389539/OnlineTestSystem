using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

public static class ConfigPackageConstants
{
    public const string SchemaName = "OnlineTestSystem.ConfigPackage";
    /// <summary>
    /// v9：当前配置包格式。全局电压设置（试验电压 / 电压差阈值 / 直流补偿 / 直流小数位）
    /// + 统一标定系数（移除 Amend3a/Amend3b 两档，固定 ProfileKey=Default）。
    /// 旧版配置包按当前版本严格拒绝。
    /// </summary>
    public const int CurrentSchemaVersion = 9;
    public const string FileExtension = ".otspkg";
    public const string FileFilter = "Config package (*.otspkg)|*.otspkg|JSON (*.json)|*.json";
}

/// <summary>
/// 工位配置包：机型参数 + 标定系数 + 运行设置 + 标签设置。
/// 用于多工位克隆、参数下发与备份还原；不包含测试记录与班次产量。
/// </summary>
public sealed class ConfigPackage
{
    public string Schema { get; set; } = ConfigPackageConstants.SchemaName;
    public int SchemaVersion { get; set; } = ConfigPackageConstants.CurrentSchemaVersion;

    public string AppVersion { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string SourceMachine { get; set; } = Environment.MachineName;
    public string Note { get; set; } = string.Empty;

    public List<VacuumModelSetting> Models { get; set; } = new();
    public List<CalibrationProfile> Calibrations { get; set; } = new();
    public ConfigSettings Settings { get; set; } = new();
}

/// <summary>
/// 只包含可跨工位复用的字段；Language 等个人偏好与班次产量不进入配置包。
/// 测试口径、条码开关、标签规格等随配方保存在 Models[i] 上。
/// </summary>
public sealed class ConfigSettings
{
    public string ActiveModelName { get; set; } = string.Empty;

    public string Com4I4D { get; set; } = "COM1";
    public string Com218A { get; set; } = "COM3";
    public string ComZWD415 { get; set; } = "COM2";
    public string ComDwsp { get; set; } = "COM4";
    public string ComPowerSupply { get; set; } = "COM5";
    public string ComAcPowerSource { get; set; } = "COM6";

    /// <summary>
    /// 旧配置包（871XC 时代）的电参数仪端口别名：仅在导入旧 .otspkg 时读入，导出时不写出，
    /// 避免历史工位配置导入后静默丢失端口设置。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Com871XC { get; set; }
    public bool EnablePowerSupply { get; set; } = true;
    public PowerSupplyProtocol PowerSupplyProtocol { get; set; } = PowerSupplyProtocol.ModbusRtu;
    public bool EnableAcPowerSource { get; set; } = true;
    public bool EnableStandbyProductDetection { get; set; }
    public bool EnableRpmSensor { get; set; }
    public string ComRpm { get; set; } = string.Empty;

    /// <summary>全局试验电压（V）；与旧版 RATEVOLTAGE 一致，所有机型共用。</summary>
    public double TestVoltage { get; set; } = 220.0;
    /// <summary>启动电压差提示阈值（V）；与旧版 VolDiffer 一致。</summary>
    public double VoltageDifferenceLimitV { get; set; } = 5.0;
    /// <summary>直流电源设定电压静态补偿（V）；与旧版 DCVCompensation 一致。</summary>
    public double DcVoltageCompensation { get; set; } = 0.0;
    /// <summary>直流电源设定电压小数位数；与旧版 DCVDecimalPlaces 一致。</summary>
    public int DcVoltageDecimalPlaces { get; set; } = 3;

    public string IoChannelMapJson { get; set; } = string.Empty;

    public bool UseMockHardware { get; set; }
    public bool EnableTempHumiSensor { get; set; }

    public double DefaultTempC { get; set; } = 20;
    public double DefaultHumidityRh { get; set; } = 60;
    public double DefaultPressureKpa { get; set; } = 101.3;

    /// <summary>环境数据处理策略：Strict / Production / Engineering（Mock 自动按 Simulation）。</summary>
    public EnvironmentPolicy EnvironmentProcessingPolicy { get; set; } = EnvironmentPolicy.Production;

    /// <summary>打印机名属于工位（一台机器一台打印机）；尺寸随配方。</summary>
    public string LabelPrinterName { get; set; } = string.Empty;

    /// <summary>生成配置包的 Settings 段。</summary>
    public static ConfigSettings From(AppRuntimeSettings s) => new()
    {
        ActiveModelName = s.ActiveModelName,
        Com4I4D = s.Com4I4D,
        Com218A = s.Com218A,
        ComZWD415 = s.ComZWD415,
        ComDwsp = s.ComDwsp,
        ComPowerSupply = s.ComPowerSupply,
        ComAcPowerSource = s.ComAcPowerSource,
        EnablePowerSupply = s.EnablePowerSupply,
        PowerSupplyProtocol = s.PowerSupplyProtocol,
        EnableAcPowerSource = s.EnableAcPowerSource,
        EnableStandbyProductDetection = s.EnableStandbyProductDetection,
        EnableRpmSensor = s.EnableRpmSensor,
        ComRpm = s.ComRpm,
        TestVoltage = s.TestVoltage,
        VoltageDifferenceLimitV = s.VoltageDifferenceLimitV,
        DcVoltageCompensation = s.DcVoltageCompensation,
        DcVoltageDecimalPlaces = s.DcVoltageDecimalPlaces,
        IoChannelMapJson = s.IoChannelMapJson,
        UseMockHardware = s.UseMockHardware,
        EnableTempHumiSensor = s.EnableTempHumiSensor,
        DefaultTempC = s.DefaultTempC,
        DefaultHumidityRh = s.DefaultHumidityRh,
        DefaultPressureKpa = s.DefaultPressureKpa,
        EnvironmentProcessingPolicy = s.EnvironmentProcessingPolicy,
        LabelPrinterName = s.LabelPrinterName
    };

    /// <summary>把工位级设置写回实体。</summary>
    public void ApplyRuntimeTo(AppRuntimeSettings target)
    {
        target.ActiveModelName = ActiveModelName;
        target.Com4I4D = Com4I4D;
        target.Com218A = Com218A;
        target.ComZWD415 = Com871XC ?? ComZWD415;
        target.ComDwsp = ComDwsp;
        target.ComPowerSupply = ComPowerSupply;
        target.ComAcPowerSource = ComAcPowerSource;
        target.EnablePowerSupply = EnablePowerSupply;
        target.PowerSupplyProtocol = PowerSupplyProtocol;
        target.EnableAcPowerSource = EnableAcPowerSource;
        target.EnableStandbyProductDetection = EnableStandbyProductDetection;
        target.EnableRpmSensor = EnableRpmSensor;
        target.ComRpm = ComRpm ?? string.Empty;
        target.TestVoltage = TestVoltage;
        target.VoltageDifferenceLimitV = VoltageDifferenceLimitV;
        target.DcVoltageCompensation = DcVoltageCompensation;
        target.DcVoltageDecimalPlaces = DcVoltageDecimalPlaces;
        target.IoChannelMapJson = IoChannelMapJson;
        target.UseMockHardware = UseMockHardware;
        target.EnableTempHumiSensor = EnableTempHumiSensor;
        target.DefaultTempC = DefaultTempC;
        target.DefaultHumidityRh = DefaultHumidityRh;
        target.DefaultPressureKpa = DefaultPressureKpa;
        target.EnvironmentProcessingPolicy = EnvironmentProcessingPolicy;
    }

    public void ApplyLabelTo(AppRuntimeSettings target)
    {
        target.LabelPrinterName = LabelPrinterName;
    }
}

[Flags]
public enum ConfigImportScope
{
    None = 0,
    Models = 1,
    Calibration = 2,
    Runtime = 4,
    Label = 8,
    All = Models | Calibration | Runtime | Label
}

/// <summary>校验问题：Code 是资源键，Detail 是机型名/字段等上下文，由 UI 本地化后展示。</summary>
public sealed record ConfigValidationIssue(string Code, string Detail = "");

/// <summary>导入前的变更预览：只统计不写库，供用户确认。</summary>
public sealed record ConfigPackagePreview(
    string SourceMachine,
    DateTime CreatedAt,
    string AppVersion,
    string Note,
    IReadOnlyList<string> NewModels,
    IReadOnlyList<string> UpdatedModels,
    int CalibrationCount,
    IReadOnlyList<string> Warnings)
{
    public int TotalModelCount => NewModels.Count + UpdatedModels.Count;
}

public sealed record ConfigImportResult(
    int ModelsAdded,
    int ModelsUpdated,
    int CalibrationsSaved,
    string BackupPath);
