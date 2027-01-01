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

    // 预留扩展步骤标识：已提供可注册的步骤骨架，但尚未接入配方参数/限值/界面/数据库，
    // 因此不进入 All，配方与配置校验不会把它们当成可配置步骤。
    public const string Leakage = "Leakage";
    public const string MotorSpeed = "MotorSpeed";
    public const string TemperatureRise = "TemperatureRise";

    public static readonly string[] All = { Open, Eta1, Eta2, Eta3, Vac };

    public static readonly string[] Efficiency = { Eta1, Eta2, Eta3 };

    public static bool IsEfficiency(string step) => step is Eta1 or Eta2 or Eta3;

    /// <summary>
    /// 该步骤的继电器通道动作（四缸堵孔机型：true = 通 = 堵孔缸伸出堵住该孔）。通道号按 <see cref="IoChannelMapping"/>（可在系统设置页配置）取，
    /// 未传入时使用默认映射：Y3 全开气缸、Y4 效率1气缸、Y9 效率2气缸、Y10 效率3气缸。
    /// 四只缸全部用于堵孔：每个工况只留目标孔通气（该孔气缸缩回 false），其余三孔的气缸伸出堵住（true）；全堵（Vac）四只全部伸出。
    /// <para>
    /// 两孔位机型（配方未启用效率2/3，只用 Y3/Y4 两只缸，Y9/Y10 空闲）的实机接线与四缸机不同：
    /// Y3 通则堵住全开孔（缩回全开孔通气）；Y4 通则打开效率孔（缩回则堵住效率/全闭）。
    /// 实机实测真空度：Y3=OFF,Y4=OFF（全开）0.255 kPa &lt; Y3=ON,Y4=ON（效率1）13.4 kPa &lt; Y3=ON,Y4=OFF（全闭）16.6 kPa，
    /// 且 Y9/Y10 对气路无影响，因此两孔位机型必须走下面的专用组合，不能再套用四缸「true=堵孔」组合，
    /// 否则效率1 会变成全闭（真空最大）、全闭反而变成效率状态（真空居中）。
    /// </para>
    /// 真实执行与「预演执行计划」共用这一份，避免界面显示的流程和机器实际跑的分叉。
    /// 安全约束：步骤动作只操作气缸，不再触碰红绿灯——绿灯是正式产品放行信号，
    /// 只能由 IProductReleasePolicy 评估后统一驱动（旧版 Eta3 中途点亮绿灯已废止）。
    /// </summary>
    public static IReadOnlyList<(int Channel, bool On)> Channels(string step, IoChannelMapping? map = null)
        => Channels(step, map, twoHole: false);

    /// <summary>按配方选择气缸布局：未启用效率2/3 的两孔位机型走 Y3/Y4 专用组合。</summary>
    public static IReadOnlyList<(int Channel, bool On)> Channels(string step, VacuumModelSetting model, IoChannelMapping? map = null)
        => Channels(step, map, UsesTwoHoleCylinders(model));

    /// <summary>两孔位机型判定：未启用效率2/3（只用 Y3/Y4 两只缸）即按两孔位布局执行。</summary>
    public static bool UsesTwoHoleCylinders(VacuumModelSetting model)
        => !model.EnableEta2Test && !model.EnableEta3Test;

    /// <summary>按指定布局取通道动作；twoHole=true 时使用两孔位机型实机接线实测组合（只动 Y3/Y4，Y9/Y10 保持空闲）。</summary>
    public static IReadOnlyList<(int Channel, bool On)> Channels(string step, IoChannelMapping? map, bool twoHole)
    {
        var m = map ?? IoChannelMapping.Default;
        if (twoHole)
        {
            return step switch
            {
                // 两孔位实机：Y3=OFF 全开孔通气，Y4=OFF 效率孔关闭
                Open => new[] { (m.OpenCylinder, false), (m.EtaCylinder, false) },
                // 两孔位实机：Y3=ON 堵住全开孔，Y4=ON 打开效率1孔
                Eta1 => new[] { (m.OpenCylinder, true), (m.EtaCylinder, true) },
                // 两孔位实机：Y3=ON 堵住全开孔，Y4=OFF 关闭效率孔（全闭，真空最大）
                _ => new[] { (m.OpenCylinder, true), (m.EtaCylinder, false) }
            };
        }

        return step switch
        {
            // 全开：留全开孔（50mm），堵住三只效率孔
            Open => new[] { (m.OpenCylinder, false), (m.EtaCylinder, true), (m.EtaCylinder2, true), (m.EtaCylinder3, true) },
            // 效率1：留效率1孔，堵住全开孔与效率2/3孔
            Eta1 => new[] { (m.OpenCylinder, true), (m.EtaCylinder, false), (m.EtaCylinder2, true), (m.EtaCylinder3, true) },
            // 效率2：留效率2孔，堵住全开孔与效率1/3孔
            Eta2 => new[] { (m.OpenCylinder, true), (m.EtaCylinder, true), (m.EtaCylinder2, false), (m.EtaCylinder3, true) },
            // 效率3：留效率3孔，堵住全开孔与效率1/2孔
            Eta3 => new[] { (m.OpenCylinder, true), (m.EtaCylinder, true), (m.EtaCylinder2, true), (m.EtaCylinder3, false) },
            // 真空（全堵）：四孔全部堵住
            _ => new[] { (m.OpenCylinder, true), (m.EtaCylinder, true), (m.EtaCylinder2, true), (m.EtaCylinder3, true) }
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

    /// <summary>
    /// 显式「全部关闭」标记。空串表示沿用步骤默认判定集合，不能同时表示「全部关闭」——
    /// 否则界面取消勾选所有判定项后会被引擎误读成默认集合，产生无依据的 OK。
    /// </summary>
    public const string None = "None";

    public static bool IsNone(string? raw)
        => string.Equals(raw?.Trim(), None, StringComparison.OrdinalIgnoreCase);

    public static string[] ParseItems(string? raw)
        => string.IsNullOrWhiteSpace(raw) || IsNone(raw)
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

    /// <summary>该指标在本步骤是否参与判定。空串走步骤默认，「None」表示显式全部关闭。</summary>
    public bool IsJudged(string itemKey)
    {
        if (string.IsNullOrWhiteSpace(JudgedItems))
            return TestSteps.Judges(Step, itemKey);
        if (TestSteps.IsNone(JudgedItems))
            return false;
        return TestSteps.ParseItems(JudgedItems).Contains(itemKey, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>按指标标识取本步骤的下限（界面展示与判定同源，避免各行自己映射字段）。</summary>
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

    /// <summary>按指标标识取本步骤的上限。</summary>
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

    /// <summary>显式设置的判定项；空串表示仍用默认，「None」表示全部关闭。</summary>
    public IReadOnlyList<string> EffectiveItems
    {
        get
        {
            if (string.IsNullOrWhiteSpace(JudgedItems))
                return TestSteps.DefaultItems(Step);
            if (TestSteps.IsNone(JudgedItems))
                return Array.Empty<string>();
            return TestSteps.ParseItems(JudgedItems);
        }
    }

    /// <summary>当前集合是否就是步骤默认值（是则存空串，保持配方干净）。</summary>
    public bool IsDefaultJudgedSet
    {
        get
        {
            var effective = EffectiveItems;
            var defaults = TestSteps.DefaultItems(Step);
            return effective.Count == defaults.Count && effective.All(defaults.Contains);
        }
    }

    public ModelStepLimit Clone() => (ModelStepLimit)MemberwiseClone();
}
