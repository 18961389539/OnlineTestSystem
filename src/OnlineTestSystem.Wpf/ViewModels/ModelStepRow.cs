using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 配方页「一行一步」的行模型：启用、时长、孔径，以及六组上下限。
/// 自 v3 起六组限值随步骤独立，因此每行自带一整套。
///
/// 该步骤不产生的测量值（例如全闭的风量）由 <see cref="JudgesFlow"/> 之类的只读属性
/// 决定是否显示输入框；界面据此显示「—」，避免录入永远用不到的值。
/// </summary>
public partial class ModelStepRow : ObservableObject
{
    public ModelStepRow(string step)
    {
        Step = step;
        HasHole = step != TestSteps.Vac;
        // 新建/未载入配方时先按步骤默认能力预置判定项，
        // 否则「只勾了启用、没载入过」的行会因为零判定项被校验拦住。
        ApplyJudgedItems(TestSteps.DefaultItems(step));
    }

    public string Step { get; }

    /// <summary>本地化的步骤名（全开 / 效率 1 …）。</summary>
    [ObservableProperty] private string _label = string.Empty;

    /// <summary>步骤副标题：孔板直径或判定项数量。</summary>
    [ObservableProperty] private string _subLabel = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRowEditable))]
    private bool _isEnabled;

    [ObservableProperty] private int _time = 1;
    [ObservableProperty] private double _hole;
    /// <summary>全闭没有孔板，孔径列显示「—」。</summary>
    [ObservableProperty] private bool _hasHole = true;

    [ObservableProperty] private double _powerLo;
    [ObservableProperty] private double _powerHi;
    [ObservableProperty] private double _curLo;
    [ObservableProperty] private double _curHi;
    [ObservableProperty] private double _qLo;
    [ObservableProperty] private double _qHi;
    [ObservableProperty] private double _vacLo;
    [ObservableProperty] private double _vacHi;
    [ObservableProperty] private double _p2Lo;
    [ObservableProperty] private double _p2Hi;
    [ObservableProperty] private double _efficLo;
    [ObservableProperty] private double _efficHi;

    /// <summary>未启用的步骤整行置灰：值保留在配方里，只是不参与测试。</summary>
    public bool IsRowEditable => IsEnabled;

    /// <summary>顺序调整按钮的可用状态，由 ViewModel 在重排后统一刷新。</summary>
    [ObservableProperty] private bool _canMoveUp;
    [ObservableProperty] private bool _canMoveDown;

    /// <summary>
    /// 相对「载入时基线」这一行是否有改动。
    /// 只做行级标记：5 行 × 14 格的逐格高亮需要几十个绑定，
    /// 保存前的变更清单已经能定位到具体步骤与指标。
    /// </summary>
    [ObservableProperty] private bool _hasChanges;

    // ── 执行顺序（v3.4）──────────────────────────────────────────────
    // 序号与「是否末位」都只用于显示：表格左列的序号徽标、流程条里最后一个箭头要藏起来。

    /// <summary>1 起的执行序号。配方换了顺序，这里跟着变。</summary>
    [ObservableProperty] private int _orderNo = 1;

    /// <summary>流程条里最后一个步骤不画箭头。</summary>
    [ObservableProperty] private bool _isLastInFlow;

    // ── 判定项开关（v3.1）──────────────────────────────────────────────
    // 「判不判」与「测不测」分开：关掉的指标照常测量、照常落库与进报告，
    // 只是不参与 OK/NG 汇总。默认值来自步骤能力（TestSteps），现场可逐格裁剪。

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgeCount))]
    private bool _judgesPower;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgeCount))]
    private bool _judgesCurrent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgeCount))]
    private bool _judgesFlow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgeCount))]
    private bool _judgesVacuum;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgeCount))]
    private bool _judgesInletPower;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JudgeCount))]
    private bool _judgesEfficiency;

    /// <summary>风量判定复选框的提示：全闭默认不判风量，需要单独说明。</summary>
    [ObservableProperty] private string _flowJudgeTooltip = string.Empty;

    public int JudgeCount
        => (JudgesPower ? 1 : 0) + (JudgesCurrent ? 1 : 0) + (JudgesFlow ? 1 : 0)
         + (JudgesVacuum ? 1 : 0) + (JudgesInletPower ? 1 : 0) + (JudgesEfficiency ? 1 : 0);

    public bool IsJudged(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => JudgesPower,
        JudgeItemKeys.Current => JudgesCurrent,
        JudgeItemKeys.Flow => JudgesFlow,
        JudgeItemKeys.Vacuum => JudgesVacuum,
        JudgeItemKeys.InletPower => JudgesInletPower,
        JudgeItemKeys.InletEfficiency => JudgesEfficiency,
        _ => false
    };

    private void ApplyJudgedItems(IReadOnlyCollection<string> items)
    {
        JudgesPower = items.Contains(JudgeItemKeys.Power, StringComparer.OrdinalIgnoreCase);
        JudgesCurrent = items.Contains(JudgeItemKeys.Current, StringComparer.OrdinalIgnoreCase);
        JudgesFlow = items.Contains(JudgeItemKeys.Flow, StringComparer.OrdinalIgnoreCase);
        JudgesVacuum = items.Contains(JudgeItemKeys.Vacuum, StringComparer.OrdinalIgnoreCase);
        JudgesInletPower = items.Contains(JudgeItemKeys.InletPower, StringComparer.OrdinalIgnoreCase);
        JudgesEfficiency = items.Contains(JudgeItemKeys.InletEfficiency, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>与步骤默认一致时存空串；全部关闭时存显式 None，避免被误解为默认集合。</summary>
    private string BuildJudgedItems()
    {
        var selected = TestSteps.ItemOrder.Where(IsJudged).ToList();
        if (selected.Count == 0) return TestSteps.None;
        var defaults = TestSteps.DefaultItems(Step);
        bool isDefault = selected.Count == defaults.Count && selected.All(defaults.Contains);
        return isDefault ? string.Empty : TestSteps.FormatItems(selected);
    }

    public ModelStepRow Load(ModelStepLimit limit, bool enabled, int time, double hole)
    {
        IsEnabled = enabled;
        Time = time;
        Hole = hole;
        PowerLo = limit.PowerLo;
        PowerHi = limit.PowerHi;
        CurLo = limit.CurLo;
        CurHi = limit.CurHi;
        QLo = limit.QLo;
        QHi = limit.QHi;
        VacLo = limit.VacLo;
        VacHi = limit.VacHi;
        P2Lo = limit.P2Lo;
        P2Hi = limit.P2Hi;
        EfficLo = limit.EfficLo;
        EfficHi = limit.EfficHi;
        ApplyJudgedItems(limit.EffectiveItems);
        return this;
    }

    /// <summary>
    /// 把另一行的六组限值与判定开关整体拷过来。
    /// 启用状态、时长、孔径属于步骤自身，不拷——效率 1/2/3 往往只有孔径不同，限值是同一套。
    /// </summary>
    public void CopyLimitsFrom(ModelStepRow source)
    {
        PowerLo = source.PowerLo;
        PowerHi = source.PowerHi;
        CurLo = source.CurLo;
        CurHi = source.CurHi;
        QLo = source.QLo;
        QHi = source.QHi;
        VacLo = source.VacLo;
        VacHi = source.VacHi;
        P2Lo = source.P2Lo;
        P2Hi = source.P2Hi;
        EfficLo = source.EfficLo;
        EfficHi = source.EfficHi;

        JudgesPower = source.JudgesPower;
        JudgesCurrent = source.JudgesCurrent;
        JudgesFlow = source.JudgesFlow;
        JudgesVacuum = source.JudgesVacuum;
        JudgesInletPower = source.JudgesInletPower;
        JudgesEfficiency = source.JudgesEfficiency;
    }

    public ModelStepLimit ToLimit(int modelId = 0) => new()
    {
        ModelId = modelId,
        Step = Step,
        PowerLo = PowerLo,
        PowerHi = PowerHi,
        CurLo = CurLo,
        CurHi = CurHi,
        QLo = QLo,
        QHi = QHi,
        VacLo = VacLo,
        VacHi = VacHi,
        P2Lo = P2Lo,
        P2Hi = P2Hi,
        EfficLo = EfficLo,
        EfficHi = EfficHi,
        JudgedItems = BuildJudgedItems()
    };

    /// <summary>只校验该步骤实际参与判定的指标；未判定的项不设约束。</summary>
    public bool HasInvalidRange()
        => (JudgesPower && !InRange(PowerLo, PowerHi))
           || (JudgesCurrent && !InRange(CurLo, CurHi))
           || (JudgesFlow && !InRange(QLo, QHi))
           || (JudgesVacuum && !InRange(VacLo, VacHi))
           || (JudgesInletPower && !InRange(P2Lo, P2Hi))
           || (JudgesEfficiency && !InRange(EfficLo, EfficHi));

    private static bool InRange(double lo, double hi)
        => double.IsFinite(lo) && double.IsFinite(hi) && lo <= hi;
}
