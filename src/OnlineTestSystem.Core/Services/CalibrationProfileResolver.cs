using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>标定档选择所依据的供电方式。</summary>
public enum CalibrationSupplyMode
{
    ProgrammableAc,
    ProgrammableDc,
    /// <summary>外部/继电器供电：没有程控设定值，只能按稳定后的实测电压选档。</summary>
    External
}

/// <summary>
/// 统一的标定档选择规则，避免各处各写一套阈值或拿上电前的 0V 选档：
/// <list type="bullet">
/// <item>显式绑定：使用配方指定档，并校验档位存在与系数有效；</item>
/// <item>程控交流 / 直流供电：以配方试验电压选档（≤150V → Amend3b，&gt;150V → Amend3a），
/// 供电稳定后校验并冻结实测电压；</item>
/// <item>电压未知 / 无效且未显式绑定：禁止自动选档，抛出配置异常。</item>
/// </list>
/// 当前系统只有 Amend3a / Amend3b 两档；程控直流按配方直流试验电压匹配对应档位，
/// 后续若增加直流专用标定配置，在这里扩展选择规则即可。
/// </summary>
public static class CalibrationProfileResolver
{
    /// <summary>高压/低压标定档分界：&gt;150V 用 Amend3a，≤150V 用 Amend3b。</summary>
    public const double HighVoltageThresholdV = 150.0;

    /// <summary>
    /// 当前供电方案在标定档选择上属于哪一类供电方式：
    /// 继电器直供没有程控设定值，只能按稳定后的实测电压选档（External）；
    /// 程控供电按解析出的供电类型区分交流/直流。
    /// </summary>
    public static CalibrationSupplyMode SupplyModeOf(SupplyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (plan.Mode == SupplyMode.Relay) return CalibrationSupplyMode.External;

        return plan.SupplyType == PowerSupplyType.Dc
            ? CalibrationSupplyMode.ProgrammableDc
            : CalibrationSupplyMode.ProgrammableAc;
    }

    /// <summary>按配方供电类型推导标定档选择模式。</summary>
    public static CalibrationSupplyMode SupplyModeOf(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.EffectivePowerSupplyType == PowerSupplyType.Dc
            ? CalibrationSupplyMode.ProgrammableDc
            : CalibrationSupplyMode.ProgrammableAc;
    }

    /// <summary>
    /// 解析本次测试使用的标定档及选择依据。程控供电时不使用 <paramref name="measuredVoltage"/>
    /// （上电前通常为 0V），以配方试验电压选档。
    /// </summary>
    public static CalibrationSelection Resolve(
        VacuumModelSetting model,
        CalibrationSupplyMode supplyMode,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b,
        double? measuredVoltage = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(amend3a);
        ArgumentNullException.ThrowIfNull(amend3b);

        string boundKey = model.CalibrationProfileKey?.Trim() ?? string.Empty;
        if (boundKey.Length > 0)
        {
            var bound = FindProfile(boundKey, amend3a, amend3b)
                ?? throw new TestConfigurationException(
                    ConfigErrorCodes.ProfileNotFound,
                    $"Calibration profile '{boundKey}' is missing for model '{model.ModelName}'.",
                    model.ModelName, boundKey);
            ValidateProfile(bound);
            return new CalibrationSelection(
                ProfileKey: bound.ProfileKey,
                SelectionReason: CalibrationSelectionReasons.ExplicitBinding,
                ReferenceVoltage: model.EffectiveTestVoltage,
                MeasuredVoltage: NormalizeMeasuredVoltage(measuredVoltage),
                CalibrationVersion: BuildVersion(bound));
        }

        // 外部/继电器供电：没有程控设定值，只能用稳定后的实测电压选档。
        if (supplyMode == CalibrationSupplyMode.External)
        {
            if (!IsValidVoltage(measuredVoltage))
                throw UnknownVoltage(model);
            var externalProfile = SelectByVoltageCore(measuredVoltage!.Value, amend3a, amend3b);
            ValidateProfile(externalProfile);
            return new CalibrationSelection(
                externalProfile.ProfileKey,
                CalibrationSelectionReasons.ExternalMeasuredVoltage,
                ReferenceVoltage: measuredVoltage.Value,
                MeasuredVoltage: measuredVoltage.Value,
                CalibrationVersion: BuildVersion(externalProfile));
        }

        // 程控供电：以配方试验电压为准，绝不能使用上电前的实测电压（通常为 0V）。
        double recipeVoltage = model.EffectiveTestVoltage;
        if (!IsValidVoltage(recipeVoltage))
            throw UnknownVoltage(model);

        var selected = SelectByVoltageCore(recipeVoltage, amend3a, amend3b);
        ValidateProfile(selected);
        return new CalibrationSelection(
            selected.ProfileKey,
            supplyMode == CalibrationSupplyMode.ProgrammableDc
                ? CalibrationSelectionReasons.ProgrammableDcRecipeVoltage
                : CalibrationSelectionReasons.ProgrammableAcRecipeVoltage,
            ReferenceVoltage: recipeVoltage,
            MeasuredVoltage: NormalizeMeasuredVoltage(measuredVoltage),
            CalibrationVersion: BuildVersion(selected));
    }

    /// <summary>
    /// 供电稳定后的验证：要求实测电压有效，并把实测电压补进选择依据。
    /// 供电容差由 SupplyController 在稳压阶段校验；这里兜底防止无效电压被当作已验证。
    /// </summary>
    public static CalibrationSelection VerifyAfterStabilization(
        CalibrationSelection selection,
        VacuumModelSetting model,
        double? measuredVoltage)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(model);

        if (!IsValidVoltage(measuredVoltage))
        {
            throw new TestConfigurationException(
                ConfigErrorCodes.CalibrationSelectionUnknown,
                $"Stabilized supply voltage is invalid for model '{model.ModelName}'; calibration profile '{selection.ProfileKey}' cannot be verified.",
                model.ModelName);
        }

        // 程控供电按配方试验电压选档：稳定后实测电压必须在配方容差内，否则选档依据不可信。
        bool recipeBased = selection.SelectionReason
            is CalibrationSelectionReasons.ProgrammableAcRecipeVoltage
            or CalibrationSelectionReasons.ProgrammableDcRecipeVoltage;
        if (recipeBased && IsValidVoltage(selection.ReferenceVoltage))
        {
            double tolerancePct = double.IsFinite(model.VoltageTolerancePct) && model.VoltageTolerancePct >= 0
                ? model.VoltageTolerancePct
                : 1.0;
            double deviationPct = Math.Abs(measuredVoltage!.Value - selection.ReferenceVoltage)
                                  / selection.ReferenceVoltage * 100.0;
            if (deviationPct > tolerancePct)
            {
                throw new TestConfigurationException(
                    ConfigErrorCodes.CalibrationSelectionUnknown,
                    $"Stabilized supply voltage {measuredVoltage.Value:0.##} V deviates from reference {selection.ReferenceVoltage:0.##} V for model '{model.ModelName}'; calibration profile '{selection.ProfileKey}' cannot be verified.",
                    model.ModelName);
            }
        }

        return selection with { MeasuredVoltage = measuredVoltage };
    }

    /// <summary>按有效电压选择标定档；无效电压直接抛配置异常，禁止静默回退。</summary>
    public static CalibrationProfile SelectByVoltage(
        double testVolt,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b)
    {
        ArgumentNullException.ThrowIfNull(amend3a);
        ArgumentNullException.ThrowIfNull(amend3b);
        if (!IsValidVoltage(testVolt))
            throw new TestConfigurationException(
                ConfigErrorCodes.CalibrationSelectionUnknown,
                "Cannot select a calibration profile without a valid voltage.");

        var profile = SelectByVoltageCore(testVolt, amend3a, amend3b);
        ValidateProfile(profile);
        return profile;
    }

    /// <summary>按选择结果取回标定档实体，并再次校验档位存在与系数有效。</summary>
    public static CalibrationProfile ResolveProfile(
        VacuumModelSetting model,
        CalibrationSelection selection,
        CalibrationProfile amend3a,
        CalibrationProfile amend3b)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(amend3a);
        ArgumentNullException.ThrowIfNull(amend3b);

        var profile = FindProfile(selection.ProfileKey, amend3a, amend3b)
            ?? throw new TestConfigurationException(
                ConfigErrorCodes.ProfileNotFound,
                $"Calibration profile '{selection.ProfileKey}' is missing for model '{model.ModelName}'.",
                model.ModelName, selection.ProfileKey);
        ValidateProfile(profile);
        return profile;
    }

    /// <summary>
    /// 标定版本指纹：由档名、各修正系数与标准电压生成。系数任意改动都会改变版本，
    /// 不依赖数据库新增列，历史记录仍可据此判断当时用的是哪套系数。
    /// </summary>
    public static string BuildVersion(CalibrationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string canonical = string.Create(CultureInfo.InvariantCulture,
            $"{profile.ProfileKey}|{profile.KP2:R}|{profile.KEta:R}|{profile.KOpenQ:R}|{profile.KOpenCur:R}|{profile.KOpenPow:R}|{profile.KShutH:R}|{profile.KRpm:R}|{profile.StandardVoltage:R}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "v1-" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static CalibrationProfile? FindProfile(
        string key, CalibrationProfile amend3a, CalibrationProfile amend3b)
    {
        if (string.Equals(amend3a.ProfileKey, key, StringComparison.OrdinalIgnoreCase)) return amend3a;
        if (string.Equals(amend3b.ProfileKey, key, StringComparison.OrdinalIgnoreCase)) return amend3b;
        return null;
    }

    private static CalibrationProfile SelectByVoltageCore(
        double voltage, CalibrationProfile amend3a, CalibrationProfile amend3b)
        => voltage <= HighVoltageThresholdV ? amend3b : amend3a;

    private static bool IsValidVoltage(double? voltage)
        => voltage.HasValue && double.IsFinite(voltage.Value) && voltage.Value > 0;

    private static double? NormalizeMeasuredVoltage(double? voltage)
        => IsValidVoltage(voltage) ? voltage : null;

    private static TestConfigurationException UnknownVoltage(VacuumModelSetting model)
        => new(
            ConfigErrorCodes.CalibrationSelectionUnknown,
            $"Model '{model.ModelName}' cannot determine a calibration profile: test voltage and measured voltage are invalid.",
            model.ModelName);

    private static void ValidateProfile(CalibrationProfile profile)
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
}
