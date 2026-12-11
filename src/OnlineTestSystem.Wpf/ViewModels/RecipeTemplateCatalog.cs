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
                RotateVol = 220,
                UnitIsLiterPerSec = true,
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
                RotateVol = 24,
                UnitIsLiterPerSec = false,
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
