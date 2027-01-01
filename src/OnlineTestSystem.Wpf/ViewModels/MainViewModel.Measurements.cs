using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的测量区计划部分：中栏行集合完全由当前配方的执行计划（启用步骤 × 判定项）生成，
/// 不再固定为六行；值来自引擎快照的逐项结果，限值来自配方对应步骤的限值。
/// </summary>
public partial class MainViewModel
{
    private const char MeasurementKeySeparator = '\u001f';

    private readonly Dictionary<string, MeasurementItemViewModel> _measurementRowIndex = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<StepJudgement>? _lastAppliedMeasurementJudgements;
    private IReadOnlyList<StepMeasurement>? _lastAppliedMeasurementMeasurements;
    private TestSnapshot? _lastAppliedSnapshot;

    public ObservableCollection<MeasurementGroupViewModel> MeasurementGroups { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMeasurementItems))]
    private int _measurementItemCount;

    [ObservableProperty]
    private bool _isMeasurementOnlyView;

    /// <summary>当前配方至少有一个可展示的检测项；为 false 时中栏显示空态提示。</summary>
    public bool HasMeasurementItems => MeasurementItemCount > 0;

    /// <summary>
    /// 按当前配方重建中栏测量行：只包含启用步骤的判定项，并按配方执行顺序分组。
    /// 仅测量模式（或所有步骤都没有任何判定项）回退为各步骤的默认测量能力项，并标记为「仅测量」。
    /// </summary>
    internal void RebuildMeasurementRows()
    {
        var plan = TestPlan.Build(ActiveModel);
        bool measurementOnly = ActiveModel.MeasurementOnlyMode
            || plan.Steps.All(step => step.JudgeItems.Count == 0);

        MeasurementGroups.Clear();
        _measurementRowIndex.Clear();

        int count = 0;
        foreach (var step in plan.Steps)
        {
            IReadOnlyList<string> itemKeys = measurementOnly
                ? TestSteps.DefaultItems(step.Step)
                : step.JudgeItems;
            if (itemKeys.Count == 0) continue;

            var limit = ActiveModel.GetStepLimit(step.Step);
            var rows = new List<MeasurementItemViewModel>(itemKeys.Count);
            foreach (string itemKey in itemKeys)
            {
                var row = new MeasurementItemViewModel(
                    step.Step,
                    itemKey,
                    MeasurementItemLabel(itemKey),
                    MeasurementItemUnit(itemKey),
                    limit.GetUpper(itemKey).ToString("0.##"),
                    limit.GetLower(itemKey).ToString("0.##"));
                rows.Add(row);
                _measurementRowIndex[MeasurementKey(step.Step, itemKey)] = row;
                count++;
            }

            MeasurementGroups.Add(new MeasurementGroupViewModel(step.Step, MeasurementStepTitle(step.Step), rows));
        }

        MeasurementItemCount = count;
        IsMeasurementOnlyView = measurementOnly && count > 0;
        // 行对象已重建，强制下一次应用快照时重新填充各行数值。
        _lastAppliedMeasurementJudgements = null;
        _lastAppliedMeasurementMeasurements = null;
    }

    /// <summary>
    /// 把快照里的逐项结果填到当前测量行。只在对应列表引用变化时重算，
    /// 避免采样/实时帧刷新时重复遍历与格式化。
    /// </summary>
    private void ApplyMeasurementValues(TestSnapshot? snap)
    {
        if (snap == null || _measurementRowIndex.Count == 0) return;

        if (IsMeasurementOnlyView)
        {
            if (ReferenceEquals(_lastAppliedMeasurementMeasurements, snap.StepMeasurements)) return;
            _lastAppliedMeasurementMeasurements = snap.StepMeasurements;

            var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var measurement in snap.StepMeasurements)
                values[MeasurementKey(measurement.Step, measurement.ItemKey)] = measurement.Value;

            foreach (var pair in _measurementRowIndex)
            {
                pair.Value.Value = values.TryGetValue(pair.Key, out double value)
                    ? MeasuredField.FromValue(value, JudgementStatus.NotTested)
                    : MeasuredField.Empty;
            }
            return;
        }

        if (ReferenceEquals(_lastAppliedMeasurementJudgements, snap.StepJudgements)) return;
        _lastAppliedMeasurementJudgements = snap.StepJudgements;

        var judgements = new Dictionary<string, StepJudgement>(StringComparer.OrdinalIgnoreCase);
        foreach (var judgement in snap.StepJudgements)
            judgements[MeasurementKey(judgement.Step, judgement.ItemKey)] = judgement;

        foreach (var pair in _measurementRowIndex)
        {
            pair.Value.Value = judgements.TryGetValue(pair.Key, out var judgement)
                ? MeasuredField.FromValue(judgement.Value, judgement.Status)
                : MeasuredField.Empty;
        }
    }

    partial void OnFlowUnitTextChanged(string value) => UpdateMeasurementRowUnits(JudgeItemKeys.Flow, value);

    partial void OnVacuumUnitTextChanged(string value) => UpdateMeasurementRowUnits(JudgeItemKeys.Vacuum, value);

    private void UpdateMeasurementRowUnits(string itemKey, string unit)
    {
        foreach (var group in MeasurementGroups)
        {
            foreach (var row in group.Items)
            {
                if (string.Equals(row.ItemKey, itemKey, StringComparison.OrdinalIgnoreCase))
                    row.Unit = unit;
            }
        }
    }

    private static string MeasurementKey(string step, string itemKey)
        => step + MeasurementKeySeparator + itemKey;

    private static string MeasurementItemLabel(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Power => Loc.T("LblItemPower", "Power"),
        JudgeItemKeys.Current => Loc.T("LblItemCurrent", "Current"),
        JudgeItemKeys.Flow => Loc.T("LblItemFlow", "Air flow"),
        JudgeItemKeys.Vacuum => Loc.T("LblItemVacuum", "Vacuum"),
        JudgeItemKeys.InletPower => Loc.T("LblItemInletPower", "Inlet power"),
        JudgeItemKeys.InletEfficiency => Loc.T("LblItemInletEfficiency", "Inlet efficiency"),
        _ => itemKey
    };

    private string MeasurementItemUnit(string itemKey) => itemKey switch
    {
        JudgeItemKeys.Flow => FlowUnitText,
        JudgeItemKeys.Vacuum => VacuumUnitText,
        JudgeItemKeys.Current => "A",
        JudgeItemKeys.InletEfficiency => "%",
        _ => "W"
    };

    private static string MeasurementStepTitle(string step) => step switch
    {
        TestSteps.Open => Loc.T("RecipeStepOpenShort", "Open"),
        TestSteps.Eta1 => Loc.T("RecipeStepEta1Short", "Eta 1"),
        TestSteps.Eta2 => Loc.T("RecipeStepEta2Short", "Eta 2"),
        TestSteps.Eta3 => Loc.T("RecipeStepEta3Short", "Eta 3"),
        TestSteps.Vac => Loc.T("RecipeStepVacShort", "Vacuum"),
        _ => step
    };

    /// <summary>测试/预览用：直接切换展示配方并重建测量区（不触碰硬件与数据库）。</summary>
    internal void LoadModelForDisplay(VacuumModelSetting model)
    {
        ActiveModel = model;
        ApplyModelToUi();
    }
}
