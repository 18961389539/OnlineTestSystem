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
        // 标定档缺失时，下面第 58 行的 ProfileKey 比较会直接 NRE，
        // 现场看到的是「未将对象引用设置到对象的实例」，与真实原因（标定档没加载）完全对不上。
        ArgumentNullException.ThrowIfNull(amend3a);
        ArgumentNullException.ThrowIfNull(amend3b);

        if (string.IsNullOrWhiteSpace(model.ModelName))
            throw new TestConfigurationException(
                ConfigErrorCodes.NoModel, "The active test model has no name.");
        if (!model.EnableOpenTest && !model.EnableEta1Test && !model.EnableEta2Test
            && !model.EnableEta3Test && !model.EnableVacTest)
            throw new TestConfigurationException(
                ConfigErrorCodes.NoSteps, $"Model '{model.ModelName}' has no enabled test steps.", model.ModelName);

        ValidatePositive(model.QTime, nameof(model.QTime), model.ModelName);
        ValidatePositive(model.EtaTime, nameof(model.EtaTime), model.ModelName);
        ValidatePositive(model.VacTime, nameof(model.VacTime), model.ModelName);
        ValidatePositive(model.OpenHosize, nameof(model.OpenHosize), model.ModelName);
        ValidatePositive(model.PHosize, nameof(model.PHosize), model.ModelName);
        ValidatePositive(model.EffectiveTestVoltage, nameof(model.RotateVol), model.ModelName);
        ValidatePositive(model.DcVoltageThreshold, nameof(model.DcVoltageThreshold), model.ModelName);
        ValidatePositive(model.RatedFrequencyHz, nameof(model.RatedFrequencyHz), model.ModelName);
        if (!double.IsFinite(model.RatedVoltageMin) || !double.IsFinite(model.RatedVoltageMax)
            || model.RatedVoltageMin < 0 || model.RatedVoltageMax < 0
            || ((model.RatedVoltageMin > 0 || model.RatedVoltageMax > 0) && !model.HasRatedVoltageRange))
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid rated voltage range.",
                model.ModelName, nameof(model.RatedVoltageMin));
        if (!double.IsFinite(model.VoltageTolerancePct) || model.VoltageTolerancePct < 0
            || !double.IsFinite(model.FrequencyTolerancePct) || model.FrequencyTolerancePct < 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid supply tolerance.",
                model.ModelName, nameof(model.VoltageTolerancePct));
        if (!double.IsFinite(model.CurrentLimitA) || model.CurrentLimitA < 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid current limit.",
                model.ModelName, nameof(model.CurrentLimitA));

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
                ConfigErrorCodes.DcMultiplier,
                $"Model '{model.ModelName}' has an invalid DC series multiplier.", model.ModelName);

        ValidateRange(model.OpenPowerLo, model.OpenPowerHi, nameof(model.OpenPowerHi), model.ModelName);
        ValidateRange(model.QLo, model.QHi, nameof(model.QHi), model.ModelName);
        ValidateRange(model.OpenCurLo, model.OpenCurHi, nameof(model.OpenCurHi), model.ModelName);
        ValidateRange(model.P2Lo, model.P2Hi, nameof(model.P2Hi), model.ModelName);
        ValidateRange(model.EfficLo, model.EfficHi, nameof(model.EfficHi), model.ModelName);
        ValidateRange(model.VacuumLo, model.VacuumHi, nameof(model.VacuumHi), model.ModelName);

        // v3 起实际判定读 model.GetStepLimit(step)，上面这些全局字段只是旧版兼容 / 种子值来源。
        // 不校验 StepLimits 等于「真正参与判定的那套限值完全不设防」：NaN、无限大、Lo>Hi 都能静默通过，
        // 结果是所有产品判 NG 或全判 OK，而界面一句提示都没有。
        ValidateStepLimits(model);

        if (!string.IsNullOrWhiteSpace(model.CalibrationProfileKey)
            && !string.Equals(model.CalibrationProfileKey, amend3a.ProfileKey, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(model.CalibrationProfileKey, amend3b.ProfileKey, StringComparison.OrdinalIgnoreCase))
        {
            throw new TestConfigurationException(
                ConfigErrorCodes.ModelCalibrationKey,
                $"Model '{model.ModelName}' refers to missing calibration profile '{model.CalibrationProfileKey}'.",
                model.ModelName, model.CalibrationProfileKey);
        }

        ValidateCalibration(amend3a);
        ValidateCalibration(amend3b);

        // 环境参数不只是「有限」就够：AirParaCalculator.ComputeIec 里
        // 273 + RoomTempC 是分母、dM 要开负 0.67 次方，温压越界会把 NaN/Infinity
        // 一路带进判定与数据库，事后无法解释为什么整批数据是 NaN。
        if (!double.IsFinite(settings.DefaultTempC)
            || settings.DefaultTempC <= -273.0
            || settings.DefaultTempC > 200.0
            || !double.IsFinite(settings.DefaultHumidityRh)
            || settings.DefaultHumidityRh < 0
            || settings.DefaultHumidityRh > 100
            || !double.IsFinite(settings.DefaultPressureKpa)
            || settings.DefaultPressureKpa <= 0
            || settings.DefaultPressureKpa > 200)
            throw new TestConfigurationException(
                ConfigErrorCodes.DefaultEnv, "The configured default environment is outside the physically valid range.");
    }

    /// <summary>
    /// 校验分步限值。已启用步骤做完整校验（有限 + Lo&lt;=Hi + 标识可识别），
    /// 未启用步骤只校验有限性：旧配方保留的 0 值占位是合法的，不该拦住产线启动，
    /// 但 NaN/Infinity 必须拒绝——它会跟着 SpecSnapshot 一起写进 JSON 与数据库。
    /// </summary>
    private static void ValidateStepLimits(VacuumModelSetting model)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var limit in model.StepLimits)
        {
            if (!TestSteps.All.Contains(limit.Step, StringComparer.OrdinalIgnoreCase))
                throw new TestConfigurationException(
                    ConfigErrorCodes.InvalidField,
                    $"Model '{model.ModelName}' has a step limit for unknown step '{limit.Step}'.",
                    model.ModelName, nameof(limit.Step));

            // 同一步骤出现两行时限值取值取决于 EF 返回顺序，判定结果不可复现。
            if (!seen.Add(limit.Step))
                throw new TestConfigurationException(
                    ConfigErrorCodes.InvalidField,
                    $"Model '{model.ModelName}' has duplicate step limits for step '{limit.Step}'.",
                    model.ModelName, limit.Step);

            bool enabled = model.IsStepEnabled(limit.Step);

            foreach (var (field, lo, hi) in new[]
                     {
                         ("Power", limit.PowerLo, limit.PowerHi),
                         ("Current", limit.CurLo, limit.CurHi),
                         ("Flow", limit.QLo, limit.QHi),
                         ("Vacuum", limit.VacLo, limit.VacHi),
                         ("InletPower", limit.P2Lo, limit.P2Hi),
                         ("Efficiency", limit.EfficLo, limit.EfficHi)
                     })
            {
                if (!double.IsFinite(lo) || !double.IsFinite(hi))
                    throw new TestConfigurationException(
                        ConfigErrorCodes.InvalidField,
                        $"Model '{model.ModelName}' step '{limit.Step}' has a non-finite {field} limit.",
                        model.ModelName, $"{limit.Step}.{field}");

                if (enabled && lo > hi)
                    throw new TestConfigurationException(
                        ConfigErrorCodes.InvalidField,
                        $"Model '{model.ModelName}' step '{limit.Step}' has {field} lower bound greater than upper bound.",
                        model.ModelName, $"{limit.Step}.{field}");
            }
        }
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
                    ConfigErrorCodes.CalibrationCoefficient,
                    $"Calibration profile '{profile.ProfileKey}' has an invalid {name}.",
                    profile.ProfileKey, name);
        }
    }

    private static void ValidateRange(double lower, double upper, string field, string model)
    {
        if (!double.IsFinite(lower) || !double.IsFinite(upper) || lower > upper)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField, $"Model '{model}' has an invalid range for {field}.", model, field);
    }

    private static void ValidatePositive(double value, string field, string model)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField, $"Model '{model}' has an invalid {field}.", model, field);
    }
}

