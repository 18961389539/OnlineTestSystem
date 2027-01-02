using System.Text.Json;
using System.Text.Json.Serialization;

namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 测试发生时的规格快照：把当时的上下限、启用步骤、标定档随记录一起冻结。
/// 机型参数或标定系数后续被修改，历史记录的报告仍能还原当时的判定依据。
/// </summary>
public sealed class SpecSnapshot
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        // 未配置的可空字段保持 null，与「配置为 0」区分。
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public string ModelName { get; set; } = string.Empty;

    /// <summary>使用的标定档：BoxB（IEC62885-2 B 箱）/ BoxA（ASTM F558 A 箱）；历史记录可能为 Amend3a/Amend3b/Default。</summary>
    public string CalibrationProfile { get; set; } = string.Empty;

    /// <summary>测试箱型代码："B"（IEC62885-2 B 箱）或 "A"（ASTM F558 A 箱）；历史快照为空。</summary>
    public string TestBox { get; set; } = string.Empty;

    /// <summary>
    /// 标定档选择依据（选择原因、参考电压、稳定后实测电压、版本指纹）。
    /// 与 <see cref="CalibrationProfile"/> 并存：旧报告仍读档名，新报告可追溯为什么选这套系数。
    /// </summary>
    public CalibrationSelection? CalibrationSelection { get; set; }

    /// <summary>本次启用的测试步骤，逗号分隔：Open,Eta1,Eta2,Eta3,Vac。</summary>
    public string Steps { get; set; } = string.Empty;

    /// <summary>实际执行完成的步骤（逗号分隔）；老快照为空表示未记录，按启用步骤处理。</summary>
    public string ExecutedSteps { get; set; } = string.Empty;

    /// <summary>实际测量并写入记录的指标键（逗号分隔），用于区分实测 0 与未测试/跳过。</summary>
    public string MeasuredItems { get; set; } = string.Empty;

    /// <summary>
    /// 本次实际执行的步骤顺序（逗号分隔，只含启用步骤）。
    /// 顺序可配之后必须冻结：否则改配方后无法解释「为什么这条记录先测的全闭」。
    /// </summary>
    public string StepOrder { get; set; } = string.Empty;

    /// <summary>环境数据来源：Sensor / Default / Mock。</summary>
    public string EnvironmentSource { get; set; } = string.Empty;

    /// <summary>环境数据质量：Measured / Mock / Mixed / Default / Invalid。</summary>
    public string EnvironmentQuality { get; set; } = string.Empty;

    /// <summary>使用默认值替代的环境字段，逗号分隔。</summary>
    public string EnvironmentFallbackFields { get; set; } = string.Empty;

    // ── 环境数据处理明细（v3.7）────────────────────────────────────────
    // 原始值、替代原因、传感器编号与采集时间随记录冻结：报告可自证
    // 「默认参数参与了计算」，审计可追溯是传感器故障还是实际环境超限。

    /// <summary>替代原因码，见 <see cref="EnvironmentReasonCodes"/>。</summary>
    public string EnvironmentReasonCode { get; set; } = string.Empty;

    /// <summary>传感器编号/串口名。</summary>
    public string EnvironmentSensorId { get; set; } = string.Empty;

    /// <summary>环境数据采集时间。</summary>
    public DateTimeOffset? EnvironmentSampledAt { get; set; }

    /// <summary>温度原始测量值（°C）；传感器无数据时为 null。</summary>
    public double? EnvironmentRawTempC { get; set; }
    /// <summary>湿度原始测量值（%RH）；传感器无数据时为 null。</summary>
    public double? EnvironmentRawHumidityRh { get; set; }
    /// <summary>大气压原始测量值（kPa）；传感器无数据时为 null。</summary>
    public double? EnvironmentRawPressureKpa { get; set; }

    /// <summary>实际参与计算的环境温度（°C）。</summary>
    public double EnvironmentUsedTempC { get; set; }
    /// <summary>实际参与计算的环境湿度（%RH）。</summary>
    public double EnvironmentUsedHumidityRh { get; set; }
    /// <summary>实际参与计算的大气压力（kPa）。</summary>
    public double EnvironmentUsedPressureKpa { get; set; }

    /// <summary>实际生效的环境处理策略：Production / Simulation（历史记录可能含旧值 Strict / Engineering）。</summary>
    public string EnvironmentPolicy { get; set; } = string.Empty;

    /// <summary>测试时配方的环境要求：AllowFallback / RequireMeasured / RequireInRange。</summary>
    public string EnvironmentRequirement { get; set; } = string.Empty;

    /// <summary>环境数据是否满足配方要求；null = 未校验。</summary>
    public bool? EnvironmentMeetsRequirement { get; set; }

    /// <summary>测试时配方允许的环境范围（报告据此解释「为什么用默认值」）。</summary>
    public double EnvironmentTempMinC { get; set; }
    public double EnvironmentTempMaxC { get; set; }
    public double EnvironmentHumidityMinRh { get; set; }
    public double EnvironmentHumidityMaxRh { get; set; }
    public double EnvironmentPressureMinKpa { get; set; }
    public double EnvironmentPressureMaxKpa { get; set; }

    // ── 测试终态与判定覆盖度（v3.8）────────────────────────────────────
    /// <summary>测试时是否处于仅测量模式。</summary>
    public bool MeasurementOnlyMode { get; set; }

    /// <summary>测量终态：NotTested/Passed/Failed/Invalid/Incomplete/EquipmentError。</summary>
    public string TestVerdict { get; set; } = string.Empty;

    /// <summary>终态原因码（见 <see cref="TestVerdictReasonCodes"/>）。</summary>
    public string TestVerdictReasonCode { get; set; } = string.Empty;

    public int PlannedStepCount { get; set; }
    public int CompletedStepCount { get; set; }
    public int RequiredJudgementCount { get; set; }
    public int ActualJudgementCount { get; set; }
    public int InvalidMeasurementCount { get; set; }
    public int MissingJudgementCount { get; set; }

    public double QLo { get; set; }
    public double QHi { get; set; }
    public double OpenPowerLo { get; set; }
    public double OpenPowerHi { get; set; }
    public double OpenCurrentLo { get; set; }
    public double OpenCurrentHi { get; set; }
    public double P2Lo { get; set; }
    public double P2Hi { get; set; }
    public double EtaLo { get; set; }
    public double EtaHi { get; set; }
    public double VacuumLo { get; set; }
    public double VacuumHi { get; set; }

    /// <summary>
    /// 各步骤的限值快照。只冻结当时启用的步骤：未启用的步骤没有实测值，冻结了也无法复算。
    /// </summary>
    public List<SpecStepLimit> StepLimits { get; set; } = new();

    [JsonIgnore]
    public bool HasStepLimits => StepLimits is { Count: > 0 };

    /// <summary>取某步骤的冻结限值；未启用该步骤时返回 null。</summary>
    public SpecStepLimit? StepLimit(string step)
        => StepLimits?.FirstOrDefault(x => string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase));

    // ── 影响数值口径的算法参数（随配方走，必须冻结）──────────────────
    // 不参与判限，但直接改变算出来的 Q / 功率 / 电流 / 真空值，因此随记录冻结。
    public bool LegacyDivideMaxHBy3 { get; set; }
    /// <summary>多孔曲线最大值是否直接取实测最大记录（老程序 UseMaxRecord）。</summary>
    public bool UseMaxRecord { get; set; }
    /// <summary>测试时的孔板厚度（mm）；历史快照缺省按 2.0 mm。</summary>
    public double OrificePlateThicknessMm { get; set; } = 2.0;
    public double LabelWidthMm { get; set; }
    public double LabelHeightMm { get; set; }
    public bool AutoPrintLabel { get; set; }

    // ── 适用标准与试验电源条件 ──────────────────────────────────────────
    /// <summary>适用标准代码：CN / EU / US。</summary>
    public string Standard { get; set; } = "CN";

    /// <summary>风量单位：L/s / m³/min / CFM。</summary>
    public string FlowUnit { get; set; } = "L/s";

    public double RatedFrequencyHz { get; set; } = 50;
    public double VoltageTolerancePct { get; set; } = 1.0;

    // ── 电池产品 / 额定电压范围 ─────────────────────────────────────────
    public bool IsBatteryProduct { get; set; }

    /// <summary>额定电压范围；null = 未配置范围。</summary>
    public double? RatedVoltageMin { get; set; }
    public double? RatedVoltageMax { get; set; }

    /// <summary>标准 7.3.7.5 电压修正使用的额定电压 Vrv（范围中值或单值额定电压，V）。</summary>
    public double RatedVoltage { get; set; }

    /// <summary>本次试验电压：全局电源设定值（旧版 RATEVOLTAGE，V）；不一定是 Vrv。</summary>
    public double TestVoltage { get; set; }

    /// <summary>测试供电方式与闭环监控结果。</summary>
    public SupplySnapshot Supply { get; set; } = new();

    /// <summary>自适应稳定判断配置（随记录冻结，报告可解释是否启用及参数）。</summary>
    public AdaptiveStabilitySnapshot? AdaptiveStability { get; set; }

    /// <summary>各步骤稳定判断结果：固定等待 / 自适应稳定 / 超时不稳定。</summary>
    public List<StepStabilityResult> StabilityResults { get; set; } = new();

    [JsonIgnore]
    public string StandardKey => TestStandardCatalog.NormalizeCode(Standard);

    [JsonIgnore]
    public string FlowUnitKey => FlowUnit;

    [JsonIgnore]
    public PressureUnit VacuumUnit => TestStandardCatalog.VacuumUnit(TestStandardCatalog.Parse(Standard));

    /// <summary>
    /// 计算公式版本：标准公式（IEC 62885-2 7.3.7.5 / ASTM F558-21）与老程序口径的数值不可比，
    /// 必须单独成组；历史快照为空串，按老程序口径处理。
    /// </summary>
    public string FormulaVersion { get; set; } = string.Empty;

    /// <summary>当前标准公式版本标识。</summary>
    public const string CurrentFormulaVersion = "IEC62885-2-7.3.7.5|ASTM-F558-21";

    /// <summary>口径的稳定比较键（真空聚合口径 + 公式版本 + 孔板厚度）。统计分组与变更对比都走这里。</summary>
    [JsonIgnore]
    public string AlgorithmCaliberKey
        => $"{LegacyDivideMaxHBy3}|{FormulaVersion}|{OrificePlateThicknessMm.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>执行顺序的稳定比较键。统计分组与变更对比都走这里。</summary>
    [JsonIgnore]
    public string StepOrderKey => StepOrder;

    public bool HasStep(string step)
        => Steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => string.Equals(x, step, StringComparison.OrdinalIgnoreCase));

    public bool HasExecutedStep(string step)
        => ExecutedSteps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => string.Equals(x, step, StringComparison.OrdinalIgnoreCase));

    public bool HasMeasuredItem(string key)
        => MeasuredItems.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));

    public bool HasExecutionMetadata
        => !string.IsNullOrWhiteSpace(ExecutedSteps) || !string.IsNullOrWhiteSpace(MeasuredItems);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>解析记录里的快照；JSON 缺失或损坏时返回 null。</summary>
    public static SpecSnapshot? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<SpecSnapshot>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static SpecSnapshot From(
        VacuumModelSetting model,
        CalibrationProfile calibration,
        string environmentSource = "",
        CalibrationSelection? calibrationSelection = null,
        double? testVoltageOverride = null)
    {
        var quality = string.IsNullOrWhiteSpace(environmentSource)
            ? string.Empty
            : string.Equals(environmentSource, "Mock", StringComparison.OrdinalIgnoreCase)
                ? nameof(EnvironmentDataQuality.Mock)
                : string.Equals(environmentSource, "Default", StringComparison.OrdinalIgnoreCase)
                    ? nameof(EnvironmentDataQuality.Default)
                    : string.Equals(environmentSource, "Mixed", StringComparison.OrdinalIgnoreCase)
                        ? nameof(EnvironmentDataQuality.Mixed)
                        : string.Equals(environmentSource, "Invalid", StringComparison.OrdinalIgnoreCase)
                            ? nameof(EnvironmentDataQuality.Invalid)
                            : nameof(EnvironmentDataQuality.Measured);

        var snapshot = From(model, calibration, new EnvironmentReading(0, 0, 0, environmentSource), calibrationSelection, testVoltageOverride);
        snapshot.EnvironmentQuality = quality;
        return snapshot;
    }

    public static SpecSnapshot From(
        VacuumModelSetting model,
        CalibrationProfile calibration,
        EnvironmentReading environment,
        CalibrationSelection? calibrationSelection = null,
        double? testVoltageOverride = null)
    {
        var steps = new List<string>(5);
        if (model.EnableOpenTest) steps.Add("Open");
        if (model.EnableEta1Test) steps.Add("Eta1");
        if (model.EnableEta2Test) steps.Add("Eta2");
        if (model.EnableEta3Test) steps.Add("Eta3");
        if (model.EnableVacTest) steps.Add("Vac");

        return new SpecSnapshot
        {
            ModelName = model.ModelName,
            CalibrationProfile = calibrationSelection?.ProfileKey ?? calibration.ProfileKey,
            TestBox = TestBoxes.Code(TestBoxes.ResolveBox(model)),
            CalibrationSelection = calibrationSelection,
            Steps = string.Join(',', steps),
            // 只冻结「启用步骤」的执行顺序：没跑的步骤位置没有意义，写进来反而会让
            // 「挪动一个停用步骤」也改掉快照，把同一流程的数据拆成两个规格版本。
            StepOrder = string.Join(',', model.EffectiveStepOrder.Where(model.IsStepEnabled)),
            EnvironmentSource = environment.Source,
            EnvironmentQuality = environment.Quality.ToString(),
            EnvironmentFallbackFields = environment.FallbackFields,
            EnvironmentReasonCode = environment.FallbackReason,
            EnvironmentSensorId = environment.SensorId,
            EnvironmentSampledAt = environment.SampledAt,
            EnvironmentRawTempC = double.IsFinite(environment.RawTemperature) ? environment.RawTemperature : null,
            EnvironmentRawHumidityRh = double.IsFinite(environment.RawHumidity) ? environment.RawHumidity : null,
            EnvironmentRawPressureKpa = double.IsFinite(environment.RawPressureKpa) ? environment.RawPressureKpa : null,
            EnvironmentUsedTempC = environment.Temperature,
            EnvironmentUsedHumidityRh = environment.Humidity,
            EnvironmentUsedPressureKpa = environment.AtmosphericPressure,
            EnvironmentPolicy = environment.Policy,
            EnvironmentRequirement = model.EnvironmentRequirementMode.ToString(),
            EnvironmentMeetsRequirement = environment.MeetsRequirement,
            EnvironmentTempMinC = model.EnvTempMinC,
            EnvironmentTempMaxC = model.EnvTempMaxC,
            EnvironmentHumidityMinRh = model.EnvHumidityMinRh,
            EnvironmentHumidityMaxRh = model.EnvHumidityMaxRh,
            EnvironmentPressureMinKpa = model.EnvPressureMinKpa,
            EnvironmentPressureMaxKpa = model.EnvPressureMaxKpa,
            MeasurementOnlyMode = model.MeasurementOnlyMode,
            QLo = model.QLo,
            QHi = model.QHi,
            OpenPowerLo = model.OpenPowerLo,
            OpenPowerHi = model.OpenPowerHi,
            OpenCurrentLo = model.OpenCurLo,
            OpenCurrentHi = model.OpenCurHi,
            P2Lo = model.P2Lo,
            P2Hi = model.P2Hi,
            EtaLo = model.EfficLo,
            EtaHi = model.EfficHi,
            VacuumLo = model.VacuumLo,
            VacuumHi = model.VacuumHi,
            StepLimits = steps
                .Select(step =>
                {
                    var limit = model.GetStepLimit(step);
                    return new SpecStepLimit
                    {
                        Step = step,
                        JudgedItems = string.IsNullOrWhiteSpace(limit.JudgedItems) ? null : limit.JudgedItems,
                        HoleSizeMm = TestSteps.HoleSize(model, step),
                        PowerLo = limit.PowerLo,
                        PowerHi = limit.PowerHi,
                        CurLo = limit.CurLo,
                        CurHi = limit.CurHi,
                        QLo = limit.QLo,
                        QHi = limit.QHi,
                        VacLo = limit.VacLo,
                        VacHi = limit.VacHi,
                        P2Lo = limit.P2Lo,
                        P2Hi = limit.P2Hi,
                        EfficLo = limit.EfficLo,
                        EfficHi = limit.EfficHi
                    };
                })
                .ToList(),
            LegacyDivideMaxHBy3 = model.LegacyDivideMaxHBy3,
            UseMaxRecord = model.UseMaxRecord,
            OrificePlateThicknessMm = model.OrificePlateThicknessMm,
            LabelWidthMm = model.LabelWidthMm,
            LabelHeightMm = model.LabelHeightMm,
            AutoPrintLabel = model.AutoPrintLabel,
            Standard = TestStandardCatalog.CodeOf(model.Standard),
            FlowUnit = model.FlowUnitLabel,
            RatedFrequencyHz = model.RatedFrequencyHz,
            VoltageTolerancePct = model.VoltageTolerancePct,
            IsBatteryProduct = model.IsBatteryProduct,
            // TestVoltage 是全局电源设定值（旧版 RATEVOLTAGE）；标准 7.3.7.5 的 Vrv 取配方额定电压，
            // 二者分别冻结，报告与追溯才解释得清电压修正用的是哪个值。
            RatedVoltageMin = model.HasRatedVoltageRange ? model.RatedVoltageMin : null,
            RatedVoltageMax = model.HasRatedVoltageRange ? model.RatedVoltageMax : null,
            RatedVoltage = model.EffectiveTestVoltage,
            TestVoltage = testVoltageOverride ?? model.EffectiveTestVoltage,
            FormulaVersion = CurrentFormulaVersion,
            AdaptiveStability = AdaptiveStabilitySnapshot.From(model)
        };
    }
}

/// <summary>
/// 一次测试的供电快照：设定值、实测值与最大偏差随记录冻结，报告可据此说明试验供电条件。
/// </summary>
public sealed class SupplySnapshot
{
    /// <summary>供电方式：历史字段，新记录恒为 Programmable（旧记录可能为 Relay / Automatic）。</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>生效供电类型：Ac / Dc（电池产品恒为 Dc）。</summary>
    public string SupplyType { get; set; } = string.Empty;

    /// <summary>实际使用的设备：PA63000 / PSU。</summary>
    public string Device { get; set; } = string.Empty;

    public double SetVoltage { get; set; }
    public double SetFrequencyHz { get; set; }
    /// <summary>本次下发的电源限流（A）；历史快照可能为 0。</summary>
    public double SetCurrentLimitA { get; set; }

    public double? MeasuredVoltage { get; set; }
    public double? MeasuredFrequencyHz { get; set; }
    public double? MaxVoltageDeviationPct { get; set; }
    public double? MaxFrequencyDeviationPct { get; set; }

    /// <summary>全程是否都在容差内。</summary>
    public bool? WithinTolerance { get; set; }

    /// <summary>电池产品用程控直流电源（PSU）替代电池测试时为 true。</summary>
    public bool BatterySubstitute { get; set; }

    public string SerialNumber { get; set; } = string.Empty;
}

/// <summary>
/// 单个步骤的限值快照。与 <see cref="ModelStepLimit"/> 分开定义，
/// 是因为快照是「历史事实」，不能跟着实体字段的增删一起漂移。
/// </summary>
public sealed class SpecStepLimit
{
    public string Step { get; set; } = string.Empty;

    /// <summary>该步骤实际参与判定的指标（逗号分隔）。null = 用步骤默认能力。</summary>
    public string? JudgedItems { get; set; }

    /// <summary>
    /// 该步骤使用的孔板直径（mm，0 = 全闭无孔板）。随记录冻结：
    /// 孔径改变会直接改变风量、吸入功率与效率，质量统计分组必须把它计入规格版本。
    /// 历史快照缺省为 0（未知），旧记录仍按同一旧口径成组。
    /// </summary>
    public double HoleSizeMm { get; set; }

    public double PowerLo { get; set; }
    public double PowerHi { get; set; }
    public double CurLo { get; set; }
    public double CurHi { get; set; }
    public double QLo { get; set; }
    public double QHi { get; set; }
    public double VacLo { get; set; }
    public double VacHi { get; set; }
    public double P2Lo { get; set; }
    public double P2Hi { get; set; }
    public double EfficLo { get; set; }
    public double EfficHi { get; set; }

    /// <summary>该指标在当时是否参与判定；没有记录判定开关时回退到步骤默认。</summary>
    public bool IsJudged(string itemKey)
        => string.IsNullOrWhiteSpace(JudgedItems)
            ? TestSteps.Judges(Step, itemKey)
            : TestSteps.ParseItems(JudgedItems).Contains(itemKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>按指标标识取本步骤快照的下限。</summary>
    public double GetLower(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => PowerLo,
        JudgeItemKeys.Current => CurLo,
        JudgeItemKeys.Flow => QLo,
        JudgeItemKeys.Vacuum => VacLo,
        JudgeItemKeys.InletPower => P2Lo,
        JudgeItemKeys.InletEfficiency => EfficLo,
        _ => 0
    };

    /// <summary>按指标标识取本步骤快照的上限。</summary>
    public double GetUpper(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => PowerHi,
        JudgeItemKeys.Current => CurHi,
        JudgeItemKeys.Flow => QHi,
        JudgeItemKeys.Vacuum => VacHi,
        JudgeItemKeys.InletPower => P2Hi,
        JudgeItemKeys.InletEfficiency => EfficHi,
        _ => 0
    };
}
