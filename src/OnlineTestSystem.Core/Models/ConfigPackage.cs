using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

public static class ConfigPackageConstants
{
    public const string SchemaName = "OnlineTestSystem.ConfigPackage";
    public const int CurrentSchemaVersion = 1;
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

/// <summary>只包含可跨工位复用的字段；Language 等个人偏好与班次产量不进入配置包。</summary>
public sealed class ConfigSettings
{
    public string ActiveModelName { get; set; } = string.Empty;

    public bool EnableOpenTest { get; set; } = true;
    public bool EnableEta1Test { get; set; }
    public bool EnableEta2Test { get; set; }
    public bool EnableEta3Test { get; set; }
    public bool EnableVacTest { get; set; } = true;

    public string Com4I4D { get; set; } = "COM1";
    public string Com218A { get; set; } = "COM3";
    public string Com871XC { get; set; } = "COM2";
    public string ComDwsp { get; set; } = "COM4";

    public bool UseMockHardware { get; set; }
    public bool EnableTempHumiSensor { get; set; }

    public double DefaultTempC { get; set; } = 20;
    public double DefaultHumidityRh { get; set; } = 60;
    public double DefaultPressureKpa { get; set; } = 101.3;
    public bool LegacyDivideMaxHBy3 { get; set; } = true;
    public double DcVoltageThreshold { get; set; } = 60;
    public double DcSeriesMultiplier { get; set; } = 2;

    public string LabelPrinterName { get; set; } = string.Empty;
    public double LabelWidthMm { get; set; } = 60;
    public double LabelHeightMm { get; set; } = 40;
    public bool AutoPrintLabel { get; set; }

    /// <summary>是否启用条码（存于班次统计，但属于工位流程配置）。</summary>
    public bool UseBarcode { get; set; }

    public static ConfigSettings From(AppRuntimeSettings s, bool useBarcode = false) => new()
    {
        ActiveModelName = s.ActiveModelName,
        EnableOpenTest = s.EnableOpenTest,
        EnableEta1Test = s.EnableEta1Test,
        EnableEta2Test = s.EnableEta2Test,
        EnableEta3Test = s.EnableEta3Test,
        EnableVacTest = s.EnableVacTest,
        Com4I4D = s.Com4I4D,
        Com218A = s.Com218A,
        Com871XC = s.Com871XC,
        ComDwsp = s.ComDwsp,
        UseMockHardware = s.UseMockHardware,
        EnableTempHumiSensor = s.EnableTempHumiSensor,
        DefaultTempC = s.DefaultTempC,
        DefaultHumidityRh = s.DefaultHumidityRh,
        DefaultPressureKpa = s.DefaultPressureKpa,
        LegacyDivideMaxHBy3 = s.LegacyDivideMaxHBy3,
        DcVoltageThreshold = s.DcVoltageThreshold,
        DcSeriesMultiplier = s.DcSeriesMultiplier,
        LabelPrinterName = s.LabelPrinterName,
        LabelWidthMm = s.LabelWidthMm,
        LabelHeightMm = s.LabelHeightMm,
        AutoPrintLabel = s.AutoPrintLabel,
        UseBarcode = useBarcode
    };

    /// <summary>把运行设置写回实体；按导入范围调用对应的片段。</summary>
    public void ApplyRuntimeTo(AppRuntimeSettings target)
    {
        target.ActiveModelName = ActiveModelName;
        target.EnableOpenTest = EnableOpenTest;
        target.EnableEta1Test = EnableEta1Test;
        target.EnableEta2Test = EnableEta2Test;
        target.EnableEta3Test = EnableEta3Test;
        target.EnableVacTest = EnableVacTest;
        target.Com4I4D = Com4I4D;
        target.Com218A = Com218A;
        target.Com871XC = Com871XC;
        target.ComDwsp = ComDwsp;
        target.UseMockHardware = UseMockHardware;
        target.EnableTempHumiSensor = EnableTempHumiSensor;
        target.DefaultTempC = DefaultTempC;
        target.DefaultHumidityRh = DefaultHumidityRh;
        target.DefaultPressureKpa = DefaultPressureKpa;
        target.LegacyDivideMaxHBy3 = LegacyDivideMaxHBy3;
        target.DcVoltageThreshold = DcVoltageThreshold;
        target.DcSeriesMultiplier = DcSeriesMultiplier;
    }

    public void ApplyLabelTo(AppRuntimeSettings target)
    {
        target.LabelPrinterName = LabelPrinterName;
        target.LabelWidthMm = LabelWidthMm;
        target.LabelHeightMm = LabelHeightMm;
        target.AutoPrintLabel = AutoPrintLabel;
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
