using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>一次环境数据评估的结果：是否允许正式测试、是否满足配方要求、用于记录的最终策略。</summary>
public sealed record EnvironmentAssessment(
    EnvironmentPolicy Policy,
    EnvironmentRequirement Requirement,
    bool AllowsFormalTest,
    bool MeetsRequirement,
    string ReasonCode,
    string Message)
{
    /// <summary>策略/要求是否来自模拟硬件自动覆盖。</summary>
    public bool IsSimulation => Policy == EnvironmentPolicy.Simulation;
}

/// <summary>
/// 环境数据处理策略的统一判定入口。读取、开测拦截、记录快照与界面提示都走这里，
/// 避免「界面显示可用、引擎却用默认值计算」这类双口径漂移。
/// </summary>
public static class EnvironmentPolicyEvaluator
{
    /// <summary>取配方配置的环境范围；老配方（字段为零值）回退到历史默认范围。</summary>
    public static EnvironmentRange RangeOf(VacuumModelSetting model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var range = new EnvironmentRange(
            model.EnvTempMinC,
            model.EnvTempMaxC,
            model.EnvHumidityMinRh,
            model.EnvHumidityMaxRh,
            model.EnvPressureMinKpa,
            model.EnvPressureMaxKpa);
        return range.IsValid ? range : EnvironmentRange.Default;
    }

    /// <summary>Mock 硬件强制进入模拟模式；其余按系统设置。</summary>
    public static EnvironmentPolicy ResolvePolicy(AppRuntimeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.UseMockHardware) return EnvironmentPolicy.Simulation;
        return Enum.IsDefined(settings.EnvironmentProcessingPolicy)
            ? settings.EnvironmentProcessingPolicy
            : EnvironmentPolicy.Production;
    }

    /// <summary>
    /// 判定环境数据是否允许正式测试。
    /// <list type="bullet">
    /// <item>模拟：始终允许，记录标记 Mock、不进入质量统计。</item>
    /// <item>工程：始终允许，使用默认值时明确标记。</item>
    /// <item>严格：必须传感器实测且三项均在配方范围内。</item>
    /// <item>生产：按配方 EnvironmentRequirement 决定；AllowFallback 允许默认值继续。</item>
    /// </list>
    /// </summary>
    public static EnvironmentAssessment Evaluate(
        EnvironmentReading reading,
        VacuumModelSetting model,
        AppRuntimeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(settings);

        var policy = ResolvePolicy(settings);
        var requirement = Enum.IsDefined(model.EnvironmentRequirementMode)
            ? model.EnvironmentRequirementMode
            : EnvironmentRequirement.AllowFallback;
        var range = RangeOf(model);
        // 「是否满足配方要求」必须按原始实测值判断：默认值 101.3 kPa 本身在范围内，
        // 但真实环境 93 kPa 已超限，不能因为用了默认值就报告「满足」。
        double evalT = double.IsFinite(reading.RawTemperature) ? reading.RawTemperature : reading.Temperature;
        double evalH = double.IsFinite(reading.RawHumidity) ? reading.RawHumidity : reading.Humidity;
        double evalP = double.IsFinite(reading.RawPressureKpa) ? reading.RawPressureKpa : reading.AtmosphericPressure;
        bool confirmedMeasured = reading.Quality is EnvironmentDataQuality.Measured or EnvironmentDataQuality.Mock;
        bool meets = confirmedMeasured && range.Contains(evalT, evalH, evalP);
        bool measured = reading.Quality == EnvironmentDataQuality.Measured;
        string reason = string.IsNullOrWhiteSpace(reading.FallbackReason)
            ? ReasonForQuality(reading.Quality)
            : reading.FallbackReason;

        bool allows = policy switch
        {
            EnvironmentPolicy.Simulation => true,
            EnvironmentPolicy.Engineering => true,
            EnvironmentPolicy.Strict => measured && meets,
            _ => requirement switch
            {
                EnvironmentRequirement.RequireMeasured => measured,
                EnvironmentRequirement.RequireInRange => measured && meets,
                _ => true
            }
        };

        string message = allows
            ? string.Empty
            : policy == EnvironmentPolicy.Strict
                ? $"Strict environment policy requires measured data within range ({Describe(range)})."
                : $"Recipe environment requirement '{requirement}' is not met ({Describe(range)}).";

        return new EnvironmentAssessment(policy, requirement, allows, meets, reason, message);
    }

    /// <summary>把读取到的数据补齐策略、范围判定与采集信息，供记录快照冻结。</summary>
    public static EnvironmentReading WithAssessment(
        EnvironmentReading reading,
        EnvironmentAssessment assessment)
        => reading with
        {
            MeetsRequirement = assessment.MeetsRequirement,
            Policy = assessment.Policy.ToString()
        };

    /// <summary>质量等级缺省原因码（读取层已给出更具体原因时不会被覆盖）。</summary>
    public static string ReasonForQuality(EnvironmentDataQuality quality) => quality switch
    {
        EnvironmentDataQuality.Mock => EnvironmentReasonCodes.MockMode,
        EnvironmentDataQuality.Mixed => EnvironmentReasonCodes.PartialFallback,
        EnvironmentDataQuality.Default => EnvironmentReasonCodes.SensorNotConfigured,
        EnvironmentDataQuality.Invalid => EnvironmentReasonCodes.SensorInvalid,
        _ => EnvironmentReasonCodes.None
    };

    public static string Describe(EnvironmentRange range)
        => $"{range.TemperatureMinC:0.#}~{range.TemperatureMaxC:0.#} °C, "
           + $"{range.HumidityMinRh:0.#}~{range.HumidityMaxRh:0.#} %RH, "
           + $"{range.PressureMinKpa:0.#}~{range.PressureMaxKpa:0.#} kPa";
}