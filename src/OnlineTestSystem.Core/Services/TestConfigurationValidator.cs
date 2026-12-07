using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

public static class TestConfigurationValidator
{
    public static void Validate(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(model.ModelName))
            throw new TestConfigurationException(
                "CfgErrNoModel", "The active test model has no name.");
        if (!model.EnableOpenTest && !model.EnableEta1Test && !model.EnableEta2Test
            && !model.EnableEta3Test && !model.EnableVacTest)
            throw new TestConfigurationException(
                "CfgErrNoSteps", $"Model '{model.ModelName}' has no enabled test steps.", model.ModelName);

        ValidatePositive(model.QTime, nameof(model.QTime), model.ModelName);
        ValidatePositive(model.EtaTime, nameof(model.EtaTime), model.ModelName);
        ValidatePositive(model.VacTime, nameof(model.VacTime), model.ModelName);
        ValidatePositive(model.OpenHosize, nameof(model.OpenHosize), model.ModelName);
        ValidatePositive(model.PHosize, nameof(model.PHosize), model.ModelName);
        ValidatePositive(model.RotateVol, nameof(model.RotateVol), model.ModelName);
        ValidatePositive(model.DcVoltageThreshold, nameof(model.DcVoltageThreshold), model.ModelName);

        // 步骤专属参数只在该步骤启用时才有意义：旧版配置或历史配方可能保留
        // Eta2/Eta3 的 0 值。未启用时这是合法占位；启用时必须由页面或配置导入提供有效值。
        if (model.EnableEta2Test)
        {
            ValidatePositive(model.EtaTime2, nameof(model.EtaTime2), model.ModelName);
            ValidatePositive(model.PHosize2, nameof(model.PHosize2), model.ModelName);
        }
        if (model.EnableEta3Test)
        {
            ValidatePositive(model.EtaTime3, nameof(model.EtaTime3), model.ModelName);
            ValidatePositive(model.PHosize3, nameof(model.PHosize3), model.ModelName);
        }

        if (!double.IsFinite(model.DcSeriesMultiplier) || model.DcSeriesMultiplier < 1)
            throw new TestConfigurationException(
                "CfgErrDcMultiplier",
                $"Model '{model.ModelName}' has an invalid DC series multiplier.", model.ModelName);

        ValidateRange(model.OpenPowerLo, model.OpenPowerHi, nameof(model.OpenPowerHi), model.ModelName);
        ValidateRange(model.QLo, model.QHi, nameof(model.QHi), model.ModelName);
        ValidateRange(model.OpenCurLo, model.OpenCurHi, nameof(model.OpenCurHi), model.ModelName);
        ValidateRange(model.P2Lo, model.P2Hi, nameof(model.P2Hi), model.ModelName);
        ValidateRange(model.EfficLo, model.EfficHi, nameof(model.EfficHi), model.ModelName);
        ValidateRange(model.VacuumLo, model.VacuumHi, nameof(model.VacuumHi), model.ModelName);

        if (!string.IsNullOrWhiteSpace(model.CalibrationProfileKey)
            && !string.Equals(model.CalibrationProfileKey, amend3a.ProfileKey, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(model.CalibrationProfileKey, amend3b.ProfileKey, StringComparison.OrdinalIgnoreCase))
        {
            throw new TestConfigurationException(
                "CfgErrModelCalibrationKey",
                $"Model '{model.ModelName}' refers to missing calibration profile '{model.CalibrationProfileKey}'.",
                model.ModelName, model.CalibrationProfileKey);
        }

        ValidateCalibration(amend3a);
        ValidateCalibration(amend3b);

        if (!double.IsFinite(settings.DefaultTempC)
            || !double.IsFinite(settings.DefaultHumidityRh)
            || !double.IsFinite(settings.DefaultPressureKpa))
            throw new TestConfigurationException(
                "CfgErrDefaultEnv", "The configured default environment contains invalid numbers.");
    }

    private static void ValidateCalibration(CalibrationProfile profile)
    {
        foreach (var (name, value) in new[]
                 {
                     (nameof(profile.KP2), profile.KP2),
                     (nameof(profile.KEta), profile.KEta),
                     (nameof(profile.KOpenQ), profile.KOpenQ),
                     (nameof(profile.KOpenCur), profile.KOpenCur),
                     (nameof(profile.KOpenPow), profile.KOpenPow),
                     (nameof(profile.KShutH), profile.KShutH),
                     (nameof(profile.KRpm), profile.KRpm),
                     (nameof(profile.StandardVoltage), profile.StandardVoltage)
                 })
        {
            if (!double.IsFinite(value) || value <= 0)
                throw new TestConfigurationException(
                    "CfgErrCalibrationCoefficient",
                    $"Calibration profile '{profile.ProfileKey}' has an invalid {name}.",
                    profile.ProfileKey, name);
        }
    }

    private static void ValidateRange(double lower, double upper, string field, string model)
    {
        if (!double.IsFinite(lower) || !double.IsFinite(upper) || lower > upper)
            throw new TestConfigurationException(
                "CfgErrInvalidField", $"Model '{model}' has an invalid range for {field}.", model, field);
    }

    private static void ValidatePositive(double value, string field, string model)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new TestConfigurationException(
                "CfgErrInvalidField", $"Model '{model}' has an invalid {field}.", model, field);
    }
}

