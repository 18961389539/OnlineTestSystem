using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

public static class ConfigPackageConstants
{
    public const string SchemaName = "OnlineTestSystem.ConfigPackage";
    /// <summary>
    /// v1：测试项开关、真空口径、DC 缩放、条码开关、标签尺寸都是「全局」的，写在 Settings 里。
    /// v2：这些参数随配方走，写在 Models[i] 上；Settings 里的同名字段降级为「新建配方的默认值」，
    ///     仅用于向下兼容读取 v1 包（导入时自动灌入该包内所有机型）。
    /// v3：六组上下限（功率/电流/风量/真空度/吸入功率/吸入效率）随步骤独立，
    ///     写在 Models[i].StepLimits 上；导入 v2 及更早的包时，用机型上的共享值
    ///     给每个步骤复制一份，行为与升级前一致。
    /// v4：配方新增适用标准（国标/欧标/美标）、额定频率、供电方式与容差、
    ///     风量单位扩展 CFM、欧标申报值核查字段；老包缺字段时按国标默认口径导入。
    /// v5：配方新增电池产品标记、额定电压范围（自动推导试验电压）、申报值参与判定开关；
    ///     老包缺字段时按 false / 未配置范围导入，行为与升级前一致。
    /// </summary>
    public const int CurrentSchemaVersion = 5;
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
/// 标了「v1 遗留」的字段自 v2 起归属配方（Models[i]），这里保留只为读得懂旧包。
/// </summary>
public sealed class ConfigSettings
{
    public string ActiveModelName { get; set; } = string.Empty;

    // ── v1 遗留：现由 VacuumModelSetting 承载 ──────────────────────────
    public bool EnableOpenTest { get; set; } = true;
    public bool EnableEta1Test { get; set; }
    public bool EnableEta2Test { get; set; }
    public bool EnableEta3Test { get; set; }
    public bool EnableVacTest { get; set; } = true;

    public string Com4I4D { get; set; } = "COM1";
    public string Com218A { get; set; } = "COM3";
    public string Com871XC { get; set; } = "COM2";
    public string ComDwsp { get; set; } = "COM4";
    public string ComPowerSupply { get; set; } = "COM5";
    public string ComAcPowerSource { get; set; } = "COM6";
    public bool EnablePowerSupply { get; set; }
    public PowerSupplyProtocol PowerSupplyProtocol { get; set; } = PowerSupplyProtocol.ModbusRtu;
    public bool EnableAcPowerSource { get; set; }
    public string IoChannelMapJson { get; set; } = string.Empty;

    public bool UseMockHardware { get; set; }
    public bool EnableTempHumiSensor { get; set; }

    public double DefaultTempC { get; set; } = 20;
    public double DefaultHumidityRh { get; set; } = 60;
    public double DefaultPressureKpa { get; set; } = 101.3;

    // ── v1 遗留 ────────────────────────────────────────────────────────
    public bool LegacyDivideMaxHBy3 { get; set; } = true;
    public double DcVoltageThreshold { get; set; } = 60;
    public double DcSeriesMultiplier { get; set; } = 2;

    /// <summary>打印机名属于工位（一台机器一台打印机）；尺寸自 v2 起随配方。</summary>
    public string LabelPrinterName { get; set; } = string.Empty;
    // ── v1 遗留 ────────────────────────────────────────────────────────
    public double LabelWidthMm { get; set; } = 60;
    public double LabelHeightMm { get; set; } = 40;
    public bool AutoPrintLabel { get; set; }

    /// <summary>v1 遗留：是否启用条码，现由 <see cref="VacuumModelSetting.UseBarcode"/> 承载。</summary>
    public bool UseBarcode { get; set; }

    /// <summary>
    /// 生成配置包的 Settings 段。
    /// <paramref name="activeModel"/> 是当前激活配方：v1 遗留字段优先取它的口径，
    /// 因为全局列自 v2 起只是「新建配方的默认值」，导出瞬间通常是过期的
    /// ——旧版本客户端读包时只看 Settings，写成全局默认值等于把过期口径发下去。
    /// 没有激活配方（库里还没建机型）时只输出 DTO 默认值，不再读取已弃用的数据库全局列。
    /// </summary>
    public static ConfigSettings From(AppRuntimeSettings s, VacuumModelSetting? activeModel = null)
    {
        var settings = new ConfigSettings
        {
            ActiveModelName = s.ActiveModelName,
            Com4I4D = s.Com4I4D,
            Com218A = s.Com218A,
            Com871XC = s.Com871XC,
            ComDwsp = s.ComDwsp,
            ComPowerSupply = s.ComPowerSupply,
            ComAcPowerSource = s.ComAcPowerSource,
            EnablePowerSupply = s.EnablePowerSupply,
            PowerSupplyProtocol = s.PowerSupplyProtocol,
            EnableAcPowerSource = s.EnableAcPowerSource,
            IoChannelMapJson = s.IoChannelMapJson,
            UseMockHardware = s.UseMockHardware,
            EnableTempHumiSensor = s.EnableTempHumiSensor,
            DefaultTempC = s.DefaultTempC,
            DefaultHumidityRh = s.DefaultHumidityRh,
            DefaultPressureKpa = s.DefaultPressureKpa,
            LabelPrinterName = s.LabelPrinterName
        };

        if (activeModel != null)
        {
            // 激活配方才是当前产线真源；这些字段仅为 v1 客户端保留。
            settings.EnableOpenTest = activeModel.EnableOpenTest;
            settings.EnableEta1Test = activeModel.EnableEta1Test;
            settings.EnableEta2Test = activeModel.EnableEta2Test;
            settings.EnableEta3Test = activeModel.EnableEta3Test;
            settings.EnableVacTest = activeModel.EnableVacTest;
            settings.LegacyDivideMaxHBy3 = activeModel.LegacyDivideMaxHBy3;
            settings.DcVoltageThreshold = activeModel.DcVoltageThreshold;
            settings.DcSeriesMultiplier = activeModel.DcSeriesMultiplier;
            settings.UseBarcode = activeModel.UseBarcode;
            settings.LabelWidthMm = activeModel.LabelWidthMm;
            settings.LabelHeightMm = activeModel.LabelHeightMm;
            settings.AutoPrintLabel = activeModel.AutoPrintLabel;
        }

        return settings;
    }

    /// <summary>把工位级设置写回实体；测试口径类字段不再写全局（已归配方）。</summary>
    public void ApplyRuntimeTo(AppRuntimeSettings target)
    {
        target.ActiveModelName = ActiveModelName;
        target.Com4I4D = Com4I4D;
        target.Com218A = Com218A;
        target.Com871XC = Com871XC;
        target.ComDwsp = ComDwsp;
        target.ComPowerSupply = ComPowerSupply;
        target.ComAcPowerSource = ComAcPowerSource;
        target.EnablePowerSupply = EnablePowerSupply;
        target.PowerSupplyProtocol = PowerSupplyProtocol;
        target.EnableAcPowerSource = EnableAcPowerSource;
        target.IoChannelMapJson = IoChannelMapJson;
        target.UseMockHardware = UseMockHardware;
        target.EnableTempHumiSensor = EnableTempHumiSensor;
        target.DefaultTempC = DefaultTempC;
        target.DefaultHumidityRh = DefaultHumidityRh;
        target.DefaultPressureKpa = DefaultPressureKpa;
    }

    public void ApplyLabelTo(AppRuntimeSettings target)
    {
        target.LabelPrinterName = LabelPrinterName;
    }

    /// <summary>
    /// v1 → v2 兼容：把旧包里「全局」的测试口径灌入某个配方。
    /// 旧包没有机型级字段，导入时必须整包共用一份全局值，否则会退化成实体默认值。
    /// </summary>
    public void ApplyLegacyTestSettingsTo(VacuumModelSetting model)
    {
        model.EnableOpenTest = EnableOpenTest;
        model.EnableEta1Test = EnableEta1Test;
        model.EnableEta2Test = EnableEta2Test;
        model.EnableEta3Test = EnableEta3Test;
        model.EnableVacTest = EnableVacTest;
        model.LegacyDivideMaxHBy3 = LegacyDivideMaxHBy3;
        model.DcVoltageThreshold = DcVoltageThreshold;
        model.DcSeriesMultiplier = DcSeriesMultiplier;
        model.LabelWidthMm = LabelWidthMm;
        model.LabelHeightMm = LabelHeightMm;
        model.AutoPrintLabel = AutoPrintLabel;
        model.UseBarcode = UseBarcode;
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
