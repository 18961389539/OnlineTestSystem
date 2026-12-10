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
        // 口径三项用「缺字段」表示「该记录没记过」，不能写成 0：
        // DcVoltageThreshold = 0 与「阈值就是 0」在 JSON 里无法区分，会让统计把两种口径混在一起。
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public string ModelName { get; set; } = string.Empty;

    /// <summary>使用的标定档："Amend3a" / "Amend3b"。</summary>
    public string CalibrationProfile { get; set; } = string.Empty;

    /// <summary>本次启用的测试步骤，逗号分隔：Open,Eta1,Eta2,Eta3,Vac。</summary>
    public string Steps { get; set; } = string.Empty;

    /// <summary>
    /// 本次实际执行的步骤顺序（逗号分隔，只含启用步骤）。null/空 = v3.4 之前的记录，
    /// 当时固定按 全开 → 效率1 → 效率2 → 效率3 → 全闭 跑。
    /// 顺序可配之后必须冻结：否则改配方后无法解释「为什么这条记录先测的全闭」。
    /// 比较请用 <see cref="StepOrderKey"/>，它会把老记录投影成等价的默认顺序。
    /// </summary>
    public string? StepOrder { get; set; }

    /// <summary>环境数据来源：Sensor / Default / Mock。空串表示旧记录没有该字段。</summary>
    public string EnvironmentSource { get; set; } = string.Empty;

    /// <summary>环境数据质量：Measured / Mock / Mixed / Default / Invalid。</summary>
    public string EnvironmentQuality { get; set; } = string.Empty;

    /// <summary>使用默认值替代的环境字段，逗号分隔。</summary>
    public string EnvironmentFallbackFields { get; set; } = string.Empty;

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
    /// 各步骤的限值快照（v3 起）。
    /// null 或空表示这条记录生成时还是「整机一套限值」，消费者必须回退到上面的
    /// P2Lo/P2Hi 等字段，不能当成「所有分步限值都是 0」—— 那会把历史数据全判成 NG。
    /// 只冻结当时启用的步骤：未启用的步骤没有实测值，冻结了也无法复算。
    /// </summary>
    public List<SpecStepLimit>? StepLimits { get; set; }

    [JsonIgnore]
    public bool HasStepLimits => StepLimits is { Count: > 0 };

    /// <summary>取某步骤的冻结限值；没有则返回 null，由调用方决定回退策略。</summary>
    public SpecStepLimit? StepLimit(string step)
        => StepLimits?.FirstOrDefault(x => string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase));

    // ── 影响数值口径的算法参数（随配方走，必须冻结）──────────────────
    // 这三项不参与判限，但直接改变算出来的 Q / 功率 / 电流 / 真空值：
    //   · LegacyDivideMaxHBy3：真空聚合是 max/3 还是 max；
    //   · DcVoltageThreshold / DcSeriesMultiplier：低压机型是否乘串联系数。
    // 若只冻结限值，改动配方口径后历史记录虽有限值也无法复算出原值。
    //
    // 三项都是可空类型：null = 「这条记录生成时还没有这个字段」（v2 之前的老记录），
    // 与「口径值本身就是 0」不是一回事。消费者必须区分两者，否则会把老记录
    // 当成「DC 阈值 0」而误判串联系数失效，或把不同口径的数据算进同一个 Cpk。

    public bool? LegacyDivideMaxHBy3 { get; set; }
    public double? DcVoltageThreshold { get; set; }
    public double? DcSeriesMultiplier { get; set; }
    public double? LabelWidthMm { get; set; }
    public double? LabelHeightMm { get; set; }
    public bool? AutoPrintLabel { get; set; }

    /// <summary>是否记录了算法口径三项；老记录为 false，只能按当前配方解释。</summary>
    [JsonIgnore]
    public bool HasAlgorithmCaliber
        => LegacyDivideMaxHBy3.HasValue
           && DcVoltageThreshold.HasValue
           && DcSeriesMultiplier.HasValue;

    /// <summary>
    /// 口径的稳定比较键：老记录（无口径）统一成 "?"，避免把「缺字段」和「值恰好等于默认值」混为一谈。
    /// 统计分组与变更对比都走这里，两边口径不一致的数据不会被算进同一个 Cpk。
    /// </summary>
    [JsonIgnore]
    public string AlgorithmCaliberKey
        => string.Join('|',
            LegacyDivideMaxHBy3?.ToString() ?? "?",
            DcVoltageThreshold?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "?",
            DcSeriesMultiplier?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "?");

    /// <summary>
    /// 执行顺序的稳定比较键。统计分组与变更对比都走这里。
    ///
    /// v3.4 之前的记录没有 <see cref="StepOrder"/>（null），但它们当时跑的就是默认顺序；
    /// 直接拿 null 参与比较会把「升级前」和「升级后同样的默认顺序」拆成两个规格版本，
    /// 历史 Cpk 被硬生生截成两段。所以缺字段时按「启用步骤 × 默认顺序」投影还原。
    /// </summary>
    [JsonIgnore]
    public string StepOrderKey
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(StepOrder))
                return StepOrder;

            var enabled = Steps.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join(',', TestSteps.All.Where(
                step => enabled.Contains(step, StringComparer.OrdinalIgnoreCase)));
        }
    }


    public bool HasStep(string step)
        => Steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => string.Equals(x, step, StringComparison.OrdinalIgnoreCase));

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>解析历史记录里的快照；字段缺失或 JSON 损坏时返回 null，由调用方回退到当前机型。</summary>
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
        string environmentSource = "")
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

        var snapshot = From(model, calibration, new EnvironmentReading(0, 0, 0, environmentSource));
        snapshot.EnvironmentQuality = quality;
        return snapshot;
    }

    public static SpecSnapshot From(
        VacuumModelSetting model,
        CalibrationProfile calibration,
        EnvironmentReading environment)
    {
        // 启用步骤、限值、算法口径全部来自配方（VacuumModelSetting）。
        // 早期实现从全局 AppRuntimeSettings 取步骤，导致「同一记录用另一机型的开关复算」的错误。
        var steps = new List<string>(5);
        if (model.EnableOpenTest) steps.Add("Open");
        if (model.EnableEta1Test) steps.Add("Eta1");
        if (model.EnableEta2Test) steps.Add("Eta2");
        if (model.EnableEta3Test) steps.Add("Eta3");
        if (model.EnableVacTest) steps.Add("Vac");

        return new SpecSnapshot
        {
            ModelName = model.ModelName,
            CalibrationProfile = calibration.ProfileKey,
            Steps = string.Join(',', steps),
            // 只冻结「启用步骤」的执行顺序：没跑的步骤位置没有意义，写进来反而会让
            // 「挪动一个停用步骤」也改掉快照，把同一流程的数据拆成两个规格版本。
            StepOrder = string.Join(',', model.EffectiveStepOrder.Where(model.IsStepEnabled)),
            EnvironmentSource = environment.Source,
            EnvironmentQuality = environment.Quality.ToString(),
            EnvironmentFallbackFields = environment.FallbackFields,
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
                        // 默认判定集不写进 JSON：v2 老记录没有这个字段，语义就是「按步骤默认」
                        JudgedItems = string.IsNullOrWhiteSpace(limit.JudgedItems) ? null : limit.JudgedItems,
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
            DcVoltageThreshold = model.DcVoltageThreshold,
            DcSeriesMultiplier = model.DcSeriesMultiplier,
            LabelWidthMm = model.LabelWidthMm,
            LabelHeightMm = model.LabelHeightMm,
            AutoPrintLabel = model.AutoPrintLabel
        };
    }
}

/// <summary>
/// 单个步骤的限值快照。与 <see cref="ModelStepLimit"/> 分开定义，
/// 是因为快照是「历史事实」，不能跟着实体字段的增删一起漂移。
/// </summary>
public sealed class SpecStepLimit
{
    public string Step { get; set; } = string.Empty;

    /// <summary>
    /// 该步骤实际参与判定的指标（逗号分隔）。null = 用步骤默认能力，
    /// 与 v2 老记录「按步骤类型固定判定」的行为一致。
    /// </summary>
    public string? JudgedItems { get; set; }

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
}
