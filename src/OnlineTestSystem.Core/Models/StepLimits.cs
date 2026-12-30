namespace OnlineTestSystem.Core.Models;

/// <summary>
/// 测试步骤标识。与 <see cref="SpecSnapshot.Steps"/> 里用的字符串保持一致。
/// </summary>
public static class TestSteps
{
    public const string Open = "Open";
    public const string Eta1 = "Eta1";
    public const string Eta2 = "Eta2";
    public const string Eta3 = "Eta3";
    public const string Vac = "Vac";

    public static readonly string[] All = { Open, Eta1, Eta2, Eta3, Vac };

    public static readonly string[] Efficiency = { Eta1, Eta2, Eta3 };

    public static bool IsEfficiency(string step) => step is Eta1 or Eta2 or Eta3;

    /// <summary>
    /// 该步骤的继电器通道动作（true = 通）。通道号按 <see cref="IoChannelMapping"/>（可在系统设置页配置）取，
    /// 未传入时使用默认映射：Y3 全开气缸、Y4 效率气缸、Y6 绿灯、Y7 红灯。
    /// 真实执行与「预演执行计划」共用这一份，避免界面显示的流程和机器实际跑的分叉。
    /// 注意：旧版在 Eta3 步骤里确实会置红灯关、绿灯通，照实呈现。
    /// </summary>
    public static IReadOnlyList<(int Channel, bool On)> Channels(string step, IoChannelMapping? map = null)
    {
        var m = map ?? IoChannelMapping.Default;
        return step switch
        {
            Open => new[] { (m.OpenCylinder, false), (m.EtaCylinder, true) },
            Eta1 => new[] { (m.OpenCylinder, true), (m.EtaCylinder, false) },
            Eta2 => new[] { (m.OpenCylinder, false), (m.EtaCylinder, true) },
            Eta3 => new[] { (m.OpenCylinder, false), (m.EtaCylinder, false), (m.RedLight, false), (m.GreenLight, true) },
            _ => new[] { (m.OpenCylinder, true), (m.EtaCylinder, true) }
        };
    }

    /// <summary>该步骤的持续秒数（旧版叫 WaitPhase）。</summary>
    public static int Duration(VacuumModelSetting model, string step) => step switch
    {
        Open => model.QTime,
        Eta1 => model.EtaTime,
        Eta2 => model.EtaTime2,
        Eta3 => model.EtaTime3,
        _ => model.VacTime
    };

    /// <summary>该步骤的孔板直径（mm）；全堵没有孔板，返回 0。</summary>
    public static double HoleSize(VacuumModelSetting model, string step) => step switch
    {
        Open => model.OpenHosize,
        Eta1 => model.PHosize,
        Eta2 => model.PHosize2,
        Eta3 => model.PHosize3,
        _ => 0
    };

    /// <summary>该步骤是否产生并判定「输入功率」。五个步骤都测功率。</summary>
    public static bool JudgesPower(string step) => true;

    /// <summary>该步骤是否产生并判定「电流」。五个步骤都测电流。</summary>
    public static bool JudgesCurrent(string step) => true;

    /// <summary>全闭没有孔板，风量恒为 0，不判定。</summary>
    public static bool JudgesFlow(string step) => step != Vac;

    /// <summary>该步骤是否产生并判定「真空度」。</summary>
    public static bool JudgesVacuum(string step) => true;

    /// <summary>只有效率步骤会算吸入功率。</summary>
    public static bool JudgesInletPower(string step) => IsEfficiency(step);

    /// <summary>只有效率步骤会算吸入效率。</summary>
    public static bool JudgesEfficiency(string step) => IsEfficiency(step);

    /// <summary>该步骤实际参与判定的指标个数，用于界面提示与回算报告。</summary>
    public static int JudgeCount(string step)
        => (JudgesPower(step) ? 1 : 0)
         + (JudgesCurrent(step) ? 1 : 0)
         + (JudgesFlow(step) ? 1 : 0)
         + (JudgesVacuum(step) ? 1 : 0)
         + (JudgesInletPower(step) ? 1 : 0)
         + (JudgesEfficiency(step) ? 1 : 0);

    /// <summary>按指标标识查该步骤的默认判定能力。</summary>
    public static bool Judges(string step, string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => JudgesPower(step),
        JudgeItemKeys.Current => JudgesCurrent(step),
        JudgeItemKeys.Flow => JudgesFlow(step),
        JudgeItemKeys.Vacuum => JudgesVacuum(step),
        JudgeItemKeys.InletPower => JudgesInletPower(step),
        JudgeItemKeys.InletEfficiency => JudgesEfficiency(step),
        _ => false
    };

    /// <summary>该步骤默认判定的指标集合（按固定顺序，便于比较与持久化）。</summary>
    public static IReadOnlyList<string> DefaultItems(string step)
        => ItemOrder.Where(item => Judges(step, item)).ToList();

    /// <summary>指标展示顺序：与配方页表格的列顺序一致。</summary>
    public static readonly string[] ItemOrder =
    {
        JudgeItemKeys.Power,
        JudgeItemKeys.Current,
        JudgeItemKeys.Flow,
        JudgeItemKeys.Vacuum,
        JudgeItemKeys.InletPower,
        JudgeItemKeys.InletEfficiency
    };

    public static string FormatItems(IEnumerable<string> items)
        => string.Join(',', ItemOrder.Where(items.Contains));

    public static string[] ParseItems(string? raw)
        => string.IsNullOrWhiteSpace(raw)
            ? Array.Empty<string>()
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// 单个测试步骤的上下限。自 v3 起，功率 / 电流 / 风量 / 真空度 / 吸入功率 / 吸入效率
/// 六组限值全部随步骤独立：不同孔板的吸入功率与效率量级差一个数量级，
/// 用一套全局值必然误判。
///
/// 不判定的指标（例如全闭的风量）保留字段但不参与判定，界面显示为「—」，
/// 这样以后新增指标或改变判定范围时不必再改表结构。
/// </summary>
public sealed class ModelStepLimit
{
    public int Id { get; set; }

    /// <summary>
    /// 外键与导航属性都不进配置包：
    /// 导航属性会让 JSON 序列化陷入 VacuumModelSetting ↔ ModelStepLimit 的循环；
    /// 外键是工位本地主键，导出会把别的机器的 Id 带过去。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ModelId { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public VacuumModelSetting? Model { get; set; }

    /// <summary>步骤标识，见 <see cref="TestSteps"/>。</summary>
    public string Step { get; set; } = TestSteps.Open;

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

    /// <summary>
    /// 该步骤实际参与判定的指标（逗号分隔，见 <see cref="JudgeItemKeys"/>）。
    ///
    /// 空串 = 用步骤的默认能力（<see cref="TestSteps.Judges"/>）——这是绝大多数配方的状态，
    /// 也是 v3 首次升级时的状态，所以老库、老配置包不需要回填。
    /// 非空 = 现场显式裁剪过的集合，例如「效率 2 不判真空度」。
    ///
    /// 语义是「判不判」，不是「测不测」：关掉的指标照常测量、照常写库与进报告，
    /// 只是不参与 OK/NG 汇总，事后仍可回算。
    /// </summary>
    public string JudgedItems { get; set; } = string.Empty;

    /// <summary>该指标在本步骤是否参与判定。空串走步骤默认。</summary>
    public bool IsJudged(string itemKey)
        => string.IsNullOrWhiteSpace(JudgedItems)
            ? TestSteps.Judges(Step, itemKey)
            : TestSteps.ParseItems(JudgedItems).Contains(itemKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>显式设置的判定项；空串表示仍用默认。</summary>
    public IReadOnlyList<string> EffectiveItems
        => string.IsNullOrWhiteSpace(JudgedItems)
            ? TestSteps.DefaultItems(Step)
            : TestSteps.ParseItems(JudgedItems);

    /// <summary>当前集合是否就是步骤默认值（是则存空串，保持配方干净）。</summary>
    public bool IsDefaultJudgedSet
        => EffectiveItems.Count == TestSteps.DefaultItems(Step).Count
           && EffectiveItems.All(x => TestSteps.Judges(Step, x));

    public ModelStepLimit Clone() => (ModelStepLimit)MemberwiseClone();
}
