using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 新建配方预设模板：只预填「结构」（启用哪些步骤、时长、孔板、单位、口径），
/// 限值仍使用实体默认值，必须由工艺员按实际工艺确认后再保存。
/// 内置猜测的限值会直接造成批量误判，不能做。
/// </summary>
public sealed record RecipeTemplate(
    string Key,
    string Name,
    string Description,
    Func<VacuumModelSetting> Factory);

public static class RecipeTemplateCatalog
{
    public static IReadOnlyList<RecipeTemplate> Create() => new[]
    {
        new RecipeTemplate(
            "NEW-AC-220",
            Loc.T("TemplateAc220Name", "220 V AC standard"),
            Loc.T("TemplateAc220Desc", "Full open + efficiency 1 + full closed; 220 V AC, flow in L/s."),
            () => new VacuumModelSetting
            {
                ModelName = string.Empty,
                Standard = TestStandard.CN,
                RotateVol = 220,
                RatedFrequencyHz = 50,
                PowerSupplyType = PowerSupplyType.Ac,
                FlowUnit = FlowUnit.LiterPerSecond,
                EnableOpenTest = true,
                EnableEta1Test = true,
                EnableEta2Test = false,
                EnableEta3Test = false,
                EnableVacTest = true,
                QTime = 5,
                EtaTime = 5,
                VacTime = 5,
                OpenHosize = 50,
                PHosize = 19,
                CalibrationProfileKey = string.Empty
            }),
        new RecipeTemplate(
            "NEW-EU-230",
            Loc.T("TemplateEu230Name", "EU 230 V AC standard"),
            Loc.T("TemplateEu230Desc", "Full open + efficiency 1 + full closed; 230 V / 50 Hz, flow in L/s, EN 60312-1 / EN IEC 62885-2."),
            () => new VacuumModelSetting
            {
                ModelName = string.Empty,
                Standard = TestStandard.EU,
                RotateVol = 230,
                RatedFrequencyHz = 50,
                PowerSupplyType = PowerSupplyType.Ac,
                FlowUnit = FlowUnit.LiterPerSecond,
                EnableOpenTest = true,
                EnableEta1Test = true,
                EnableEta2Test = false,
                EnableEta3Test = false,
                EnableVacTest = true,
                QTime = 5,
                EtaTime = 5,
                VacTime = 5,
                OpenHosize = 50,
                PHosize = 19,
                CalibrationProfileKey = string.Empty
            }),
        new RecipeTemplate(
            "NEW-US-120",
            Loc.T("TemplateUs120Name", "US 120 V AC standard"),
            Loc.T("TemplateUs120Desc", "Full open + efficiency 1 + full closed; 120 V / 60 Hz, flow in CFM, vacuum in inH2O, ASTM F558."),
            () => new VacuumModelSetting
            {
                ModelName = string.Empty,
                Standard = TestStandard.US,
                RotateVol = 120,
                RatedFrequencyHz = 60,
                PowerSupplyType = PowerSupplyType.Ac,
                FlowUnit = FlowUnit.Cfm,
                EnableOpenTest = true,
                EnableEta1Test = true,
                EnableEta2Test = false,
                EnableEta3Test = false,
                EnableVacTest = true,
                QTime = 5,
                EtaTime = 5,
                VacTime = 5,
                OpenHosize = 50,
                PHosize = 19,
                CalibrationProfileKey = string.Empty
            }),
        new RecipeTemplate(
            "NEW-DC-24",
            Loc.T("TemplateDc24Name", "Low-voltage DC cordless"),
            Loc.T("TemplateDc24Desc", "Efficiency 1/2 + full closed; 24 V DC, flow in m³/min."),
            () => new VacuumModelSetting
            {
                ModelName = string.Empty,
                Standard = TestStandard.CN,
                RotateVol = 24,
                RatedFrequencyHz = 50,
                PowerSupplyType = PowerSupplyType.Dc,
                FlowUnit = FlowUnit.CubicMeterPerMinute,
                EnableOpenTest = false,
                EnableEta1Test = true,
                EnableEta2Test = true,
                EnableEta3Test = false,
                EnableVacTest = true,
                EtaTime = 5,
                EtaTime2 = 10,
                VacTime = 5,
                PHosize = 19,
                PHosize2 = 16,
                DcVoltageThreshold = 60,
                DcSeriesMultiplier = 2,
                CalibrationProfileKey = string.Empty
            }),
        new RecipeTemplate(
            "NEW-RECIPE",
            Loc.T("TemplateBlankName", "Blank recipe"),
            Loc.T("TemplateBlankDesc", "Start from the entity defaults and configure everything manually."),
            () => new VacuumModelSetting { ModelName = string.Empty })
    };
}
