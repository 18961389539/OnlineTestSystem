using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

public static class TestConfigurationValidator
{
    public static void Validate(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile calibration)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(calibration);

        if (string.IsNullOrWhiteSpace(model.ModelName))
            throw new TestConfigurationException(
                ConfigErrorCodes.NoModel, "The active test model has no name.");
        if (!model.EnableOpenTest && !model.EnableEta1Test && !model.EnableEta2Test
            && !model.EnableEta3Test && !model.EnableVacTest)
            throw new TestConfigurationException(
                ConfigErrorCodes.NoSteps, $"Model '{model.ModelName}' has no enabled test steps.", model.ModelName);

        // 旧版电压口径：试验电压来自全局电压设置（RATEVOLTAGE），不再使用配方级额定电压/范围。
        if (!double.IsFinite(settings.TestVoltage) || settings.TestVoltage <= 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                "The global test voltage must be greater than 0.",
                model.ModelName, nameof(settings.TestVoltage));
        if (!double.IsFinite(settings.VoltageDifferenceLimitV) || settings.VoltageDifferenceLimitV < 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                "The global voltage difference limit must not be negative.",
                model.ModelName, nameof(settings.VoltageDifferenceLimitV));
        if (!double.IsFinite(settings.DcVoltageCompensation))
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                "The global DC voltage compensation must be finite.",
                model.ModelName, nameof(settings.DcVoltageCompensation));
        if (settings.DcVoltageDecimalPlaces is < 0 or > 6)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                "The global DC voltage decimal places must be between 0 and 6.",
                model.ModelName, nameof(settings.DcVoltageDecimalPlaces));

        // 频率只在交流供电时参与显示/报告；直流（含电池产品）下解析器按 0 使用。
        if (model.EffectivePowerSupplyType == PowerSupplyType.Ac)
            ValidatePositive(model.RatedFrequencyHz, nameof(model.RatedFrequencyHz), model.ModelName);
        if (!double.IsFinite(model.VoltageTolerancePct) || model.VoltageTolerancePct < 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid supply tolerance.",
                model.ModelName, nameof(model.VoltageTolerancePct));
        // 限流允许 0（旧配方未配置，按设备最大电流运行）；超过设备最大值时由 EffectiveCurrentLimitA 收敛，
        // 避免旧数据/切换供电类型后直接阻断启动（配方页保存时仍会拦截超限输入）。
        if (!double.IsFinite(model.CurrentLimitA) || model.CurrentLimitA < 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid current limit.",
                model.ModelName, nameof(model.CurrentLimitA));

        ValidateStartGuardParameters(model);
        ValidateAdaptiveStability(model);
        ValidateVerdictPreconditions(model);

        // 步骤专属参数只在该步骤启用时才有意义：未启用时 0 是合法占位；
        // 启用时必须由页面或配置导入提供有效值。
        if (model.EnableOpenTest)
        {
            ValidatePositive(model.QTime, nameof(model.QTime), model.ModelName);
            ValidatePositive(model.OpenHosize, nameof(model.OpenHosize), model.ModelName);
        }
        if (model.EnableEta1Test)
        {
            ValidatePositive(model.EtaTime, nameof(model.EtaTime), model.ModelName);
            ValidatePositive(model.PHosize, nameof(model.PHosize), model.ModelName);
        }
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
        if (model.EnableVacTest)
            ValidatePositive(model.VacTime, nameof(model.VacTime), model.ModelName);

        // 实际判定读 model.GetStepLimit(step)。不校验 StepLimits 等于对真正参与判定的
        // 那套限值完全不设防：NaN、无限大、Lo>Hi 都能静默通过。
        // 旧整机限值字段只是界面/快照的兼容镜像，只在步骤启用且指标参与判定时连带校验。
        ValidateStepLimits(model);

        // 环境允许范围随配方配置。范围非法时引擎无法区分传感器故障与实际超限，
        // 必须在开测前拒绝，不能静默回退到历史默认范围。
        if (!model.EnvironmentRange.IsValid
            || model.EnvHumidityMinRh < 0 || model.EnvHumidityMaxRh > 100
            || model.EnvPressureMinKpa <= 0 || model.EnvPressureMaxKpa > 200
            || !Enum.IsDefined(model.EnvironmentRequirementMode))
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid environment range or requirement.",
                model.ModelName, nameof(model.EnvTempMinC));

        ValidateCalibration(calibration);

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
    /// 兼容旧调用的双档重载：统一标定系数后只使用第一套；第二套仅做合法性兜底校验，
    /// 生产路径（引擎 / 运维加载）只调用单套标定重载。
    /// </summary>
    public static void Validate(
        VacuumModelSetting model,
        AppRuntimeSettings settings,
        CalibrationProfile calibration,
        CalibrationProfile legacySecondProfile)
    {
        Validate(model, settings, calibration);
        if (legacySecondProfile != null && !ReferenceEquals(legacySecondProfile, calibration))
            ValidateCalibration(legacySecondProfile);
    }

    /// <summary>
    /// 校验复位判据与条码校验正则：阈值与连续有效时间必须合法。
    /// </summary>
    private static void ValidateStartGuardParameters(VacuumModelSetting model)
    {
        if (!double.IsFinite(model.PowerOffResetCurrentA) || model.PowerOffResetCurrentA <= 0
            || model.StartCurrentHoldMs < 0 || model.StartCurrentHoldMs > 60_000)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has invalid reset current parameters.",
                model.ModelName, nameof(model.PowerOffResetCurrentA));

        if (!string.IsNullOrWhiteSpace(model.BarcodePattern))
        {
            try
            {
                _ = new System.Text.RegularExpressions.Regex(
                    model.BarcodePattern,
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException)
            {
                throw new TestConfigurationException(
                    ConfigErrorCodes.InvalidField,
                    $"Model '{model.ModelName}' has an invalid barcode pattern.",
                    model.ModelName, nameof(model.BarcodePattern));
            }
        }
    }

    /// <summary>
    /// 校验自适应稳定判断参数：等待区间、窗口/连续窗口数、波动率与采样间隔必须合法，
    /// 避免 NaN/非法值进入稳定判断导致「永远稳定」或「永远不稳定」。
    /// </summary>
    private static void ValidateAdaptiveStability(VacuumModelSetting model)
    {
        if (model.AdaptiveMinWaitMs < 0
            || model.AdaptiveMaxWaitMs <= 0
            || model.AdaptiveMaxWaitMs < model.AdaptiveMinWaitMs
            || model.AdaptiveMaxWaitMs > 600_000)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid adaptive stability wait range.",
                model.ModelName, nameof(model.AdaptiveMaxWaitMs));

        if (model.AdaptiveWindowSize < 2 || model.AdaptiveWindowSize > 200)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid adaptive stability window size.",
                model.ModelName, nameof(model.AdaptiveWindowSize));

        if (model.AdaptiveStableWindows < 1 || model.AdaptiveStableWindows > 100)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid adaptive stability consecutive window count.",
                model.ModelName, nameof(model.AdaptiveStableWindows));

        if (!double.IsFinite(model.AdaptivePowerFluctuationPct)
            || model.AdaptivePowerFluctuationPct <= 0
            || model.AdaptivePowerFluctuationPct > 100)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid adaptive stability power fluctuation threshold.",
                model.ModelName, nameof(model.AdaptivePowerFluctuationPct));

        if (!double.IsFinite(model.AdaptiveVacuumFluctuationPct)
            || model.AdaptiveVacuumFluctuationPct <= 0
            || model.AdaptiveVacuumFluctuationPct > 100)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid adaptive stability vacuum fluctuation threshold.",
                model.ModelName, nameof(model.AdaptiveVacuumFluctuationPct));

        if (model.AdaptiveSamplingIntervalMs < 1 || model.AdaptiveSamplingIntervalMs > 5000)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' has an invalid adaptive stability sampling interval.",
                model.ModelName, nameof(model.AdaptiveSamplingIntervalMs));

        if (!string.IsNullOrWhiteSpace(model.AdaptiveStabilitySteps))
        {
            foreach (string step in TestSteps.ParseItems(model.AdaptiveStabilitySteps))
            {
                if (!TestSteps.All.Contains(step, StringComparer.OrdinalIgnoreCase))
                    throw new TestConfigurationException(
                        ConfigErrorCodes.InvalidField,
                        $"Model '{model.ModelName}' has an unknown adaptive stability step '{step}'.",
                        model.ModelName, nameof(model.AdaptiveStabilitySteps));
            }
        }
    }

    /// <summary>
    /// 校验分步限值。所有已存储行的数值必须有限、标识可识别且不重复；
    /// 有效限值（缺失行按旧共享值兜底）只在步骤启用且该指标参与判定时要求下限 ≤ 上限，
    /// 与页面 ModelStepRow.HasInvalidRange 同口径——只测不判/停用步骤的限值不设约束。
    /// 未启用步骤仍校验有限性：0 值占位合法，但 NaN/Infinity 必须拒绝——
    /// 它会跟着 SpecSnapshot 一起写进 JSON 与数据库。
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
            }
        }

        foreach (var step in TestSteps.All.Where(model.IsStepEnabled))
        {
            var limit = model.GetStepLimit(step);
            foreach (var (itemKey, field, lo, hi) in new[]
                     {
                         (JudgeItemKeys.Power, "Power", limit.PowerLo, limit.PowerHi),
                         (JudgeItemKeys.Current, "Current", limit.CurLo, limit.CurHi),
                         (JudgeItemKeys.Flow, "Flow", limit.QLo, limit.QHi),
                         (JudgeItemKeys.Vacuum, "Vacuum", limit.VacLo, limit.VacHi),
                         (JudgeItemKeys.InletPower, "InletPower", limit.P2Lo, limit.P2Hi),
                         (JudgeItemKeys.InletEfficiency, "Efficiency", limit.EfficLo, limit.EfficHi)
                     })
            {
                if (!limit.IsJudged(itemKey)) continue;
                if (!double.IsFinite(lo) || !double.IsFinite(hi) || lo > hi)
                    throw new TestConfigurationException(
                        ConfigErrorCodes.InvalidField,
                        $"Model '{model.ModelName}' step '{step}' has an invalid {field} limit.",
                        model.ModelName, $"{step}.{field}");
            }
        }

        // 旧整机字段仍是界面/快照/历史回算的兼容镜像，同样要求限值有序；
        // 但只在该步骤启用且该指标参与判定时才约束（停用步骤/只测不判不拦）。
        var openStep = model.GetStepLimit(TestSteps.Open);
        if (model.EnableOpenTest)
        {
            if (openStep.IsJudged(JudgeItemKeys.Power))
                ValidateRange(model.OpenPowerLo, model.OpenPowerHi, nameof(model.OpenPowerHi), model.ModelName);
            if (openStep.IsJudged(JudgeItemKeys.Current))
                ValidateRange(model.OpenCurLo, model.OpenCurHi, nameof(model.OpenCurHi), model.ModelName);
            if (openStep.IsJudged(JudgeItemKeys.Flow))
                ValidateRange(model.QLo, model.QHi, nameof(model.QHi), model.ModelName);
        }
        var eta1Step = model.GetStepLimit(TestSteps.Eta1);
        if (model.EnableEta1Test)
        {
            if (eta1Step.IsJudged(JudgeItemKeys.InletPower))
                ValidateRange(model.P2Lo, model.P2Hi, nameof(model.P2Hi), model.ModelName);
            if (eta1Step.IsJudged(JudgeItemKeys.InletEfficiency))
                ValidateRange(model.EfficLo, model.EfficHi, nameof(model.EfficHi), model.ModelName);
        }
        var vacStep = model.GetStepLimit(TestSteps.Vac);
        if (model.EnableVacTest && vacStep.IsJudged(JudgeItemKeys.Vacuum))
            ValidateRange(model.VacuumLo, model.VacuumHi, nameof(model.VacuumHi), model.ModelName);
    }

    private static void ValidateRange(double lower, double upper, string field, string model)
    {
        if (!double.IsFinite(lower) || !double.IsFinite(upper) || lower > upper)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField, $"Model '{model}' has an invalid range for {field}.", model, field);
    }

    private static void ValidateCalibration(CalibrationProfile profile)
    {
        if (!CalibrationHoleFactors.TryParse(profile.HoleFactorsJson, out _, out string? holeError))
        {
            throw new TestConfigurationException(
                ConfigErrorCodes.CalibrationCoefficient,
                $"Calibration profile '{profile.ProfileKey}' has invalid hole factors: {holeError}",
                profile.ProfileKey, nameof(profile.HoleFactorsJson));
        }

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

    private static void ValidatePositive(double value, string field, string model)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField, $"Model '{model}' has an invalid {field}.", model, field);
    }

    /// <summary>
    /// 终态前置条件（v3.8）：仅测量模式与申报值判定互斥；
    /// 申报值参与判定时，对应测量步骤必须启用，否则引擎无法完成申报值核查。
    /// 非仅测量模式下，任何启用步骤必须有判定项，避免「这一步永远不会 NG」。
    /// </summary>
    private static void ValidateVerdictPreconditions(VacuumModelSetting model)
    {
        if (model.MeasurementOnlyMode && model.DeclaredValuesParticipateInJudgement)
            throw new TestConfigurationException(
                ConfigErrorCodes.InvalidField,
                $"Model '{model.ModelName}' cannot combine measurement-only mode with declared-value judgement.",
                model.ModelName, nameof(model.MeasurementOnlyMode));

        if (model.DeclaredValuesParticipateInJudgement)
        {
            if (model.DeclaredInputPowerW > 0 && !model.EnableOpenTest)
                throw new TestConfigurationException(
                    ConfigErrorCodes.InvalidField,
                    $"Model '{model.ModelName}' requires the Open step for declared input power verification.",
                    model.ModelName, nameof(model.EnableOpenTest));

            bool needsEfficiency = model.DeclaredSuctionPowerW > 0 || model.DeclaredEfficiencyPct > 0;
            bool hasEfficiency = model.EnableEta1Test || model.EnableEta2Test || model.EnableEta3Test;
            if (needsEfficiency && !hasEfficiency)
                throw new TestConfigurationException(
                    ConfigErrorCodes.InvalidField,
                    $"Model '{model.ModelName}' requires an efficiency step for declared suction power/efficiency verification.",
                    model.ModelName, nameof(model.EnableEta1Test));
        }

        if (model.MeasurementOnlyMode) return;

        foreach (var step in model.EffectiveStepOrder.Where(model.IsStepEnabled))
        {
            if (model.GetStepLimit(step).EffectiveItems.Count == 0)
                throw new TestConfigurationException(
                    ConfigErrorCodes.InvalidField,
                    $"Model '{model.ModelName}' step '{step}' has no judged items; use measurement-only mode if intended.",
                    model.ModelName, step);
        }
    }
}

