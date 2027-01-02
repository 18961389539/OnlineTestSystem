using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 配置包的校验问题与警告都是「资源键」，在这里统一翻译成当前语言。
/// Data 层不引用 WPF 资源，避免后台线程/单测触碰资源字典。
/// </summary>
public static class ConfigPackageText
{
    public static string DescribeIssue(ConfigValidationIssue issue) => issue.Code switch
    {
        "CfgErrSchema" => Loc.T("CfgErrSchema", "This file is not a configuration package of this application."),
        "CfgErrVersion" => Loc.F("CfgErrVersion", "Unsupported package version: {0}.", issue.Detail),
        "CfgErrEmpty" => Loc.T("CfgErrEmpty", "The package contains no models or calibrations."),
        "CfgErrDuplicateModel" => Loc.F("CfgErrDuplicateModel", "Duplicate model name in package: {0}", issue.Detail),
        "CfgErrModelName" => Loc.T("CfgErrModelName", "A model has an empty name."),
        "CfgErrModelLimits" => Loc.F("CfgErrModelLimits", "Model '{0}': a lower limit exceeds its upper limit.", issue.Detail),
        "CfgErrModelTimes" => Loc.F("CfgErrModelTimes", "Model '{0}': test time must be at least 1s and alarm duration cannot be negative.", issue.Detail),
        "CfgErrModelHoles" => Loc.F("CfgErrModelHoles", "Model '{0}': aperture must be greater than 0.", issue.Detail),
        "CfgErrModelOrificeThickness" => Loc.F("CfgErrModelOrificeThickness", "Model '{0}': orifice plate thickness must be greater than 0.", issue.Detail),
        "CfgErrModelVoltage" => Loc.F("CfgErrModelVoltage", "Voltage setting '{0}': test voltage must be greater than 0 and voltage parameters must be valid.", issue.Detail),
        "CfgErrCalibrationKey" => Loc.F("CfgErrCalibrationKey", "Unknown calibration profile: {0}", issue.Detail),
        "CfgErrCalibrationFactor" => Loc.F("CfgErrCalibrationFactor", "Calibration '{0}': coefficients must be greater than 0.", issue.Detail),
        "CfgErrLabelSize" => Loc.T("CfgErrLabelSize", "Label size must be 20-150 mm wide and 15-150 mm high."),
        "CfgErrEnvDefaults" => Loc.T("CfgErrEnvDefaults", "Default environment values are out of range."),
        "CfgErrModelVerdict" => Loc.F("CfgErrModelVerdict", "Model '{0}': judged items or verdict configuration is invalid.", issue.Detail),
        _ => issue.Code
    };

    public static string DescribeWarning(string code) => code switch
    {
        "CfgWarnNoModels" => Loc.T("CfgWarnNoModels", "The package contains no model parameters."),
        "CfgWarnActiveModelMissing" => Loc.T("CfgWarnActiveModelMissing", "The active model does not exist on this station; the current model will be kept."),
        "CfgWarnVersionDiff" => Loc.T("CfgWarnVersionDiff", "The package was exported by a different app version; some fields may not match."),
        _ => code
    };

    public static string DescribeScope(ConfigImportScope scope) => scope switch
    {
        ConfigImportScope.Models => Loc.T("CfgScopeModels", "Model parameters"),
        ConfigImportScope.Calibration => Loc.T("CfgScopeCalibration", "Calibration coefficients"),
        ConfigImportScope.Runtime => Loc.T("CfgScopeRuntime", "Runtime settings"),
        ConfigImportScope.Label => Loc.T("CfgScopeLabel", "Labels & printing"),
        _ => scope.ToString()
    };
}
