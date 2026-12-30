using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 配方限值表的「指标优先矩阵」视图（partial 拆分）。
/// 行 = 功率/电流/风量/真空/吸入功率/吸入效率，列 = 各测试步骤，
/// 与表格视图共用同一份 <see cref="ModelStepRow"/> 数据，切换视图不复制、不丢改动。
/// </summary>
public partial class ModelSettingsViewModel
{
    public ObservableCollection<ModelStepMatrixRow> StepMatrixRows { get; } = new();

    [ObservableProperty] private bool _isMatrixView = true;

    partial void OnIsMatrixViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTableView));
        OnPropertyChanged(nameof(StepGridHintText));
    }

    /// <summary>供视图切换 RadioButton 双向绑定：选「表格」即关闭矩阵。</summary>
    public bool IsTableView
    {
        get => !IsMatrixView;
        set => IsMatrixView = !value;
    }

    public string StepGridHintText => IsMatrixView
        ? Loc.T("ModelStepMatrixHint",
            "Rows are metrics and columns are steps; edit limits directly in a cell. Excel paste and arrow-key navigation stay in the table view.")
        : Loc.T("ModelStepLimitsGridHint",
            "Each cell shows the lower limit (L) on top and the upper limit (H) below; tick the column checkbox to include this item in OK/NG judgement. Paste from Excel is supported; Enter/↓ moves down, ↑ moves up.");

    /// <summary>
    /// 按当前步骤顺序重建 6 行 × N 步的矩阵。
    /// 步骤重排、语言切换、风量单位切换时调用；普通输入不重建，避免抢焦点。
    /// </summary>
    private void BuildStepMatrix()
    {
        foreach (var row in StepMatrixRows)
        {
            foreach (var cell in row.Cells)
                cell.Detach();
        }
        StepMatrixRows.Clear();

        var definitions = new (string ItemKey, string Label, string Unit)[]
        {
            (JudgeItemKeys.Power, Loc.T("ColPowerHeader", "Power"), "W"),
            (JudgeItemKeys.Current, Loc.T("ColCurrentHeader", "Current"), "A"),
            (JudgeItemKeys.Flow, Loc.T("LblFlowCol", "Air flow"), FlowUnitLabel),
            (JudgeItemKeys.Vacuum, Loc.T("ColVacuumHeader", "Vacuum"), VacuumUnitLabel),
            (JudgeItemKeys.InletPower, Loc.T("ColInletPowerHeader", "Inlet power"), "W"),
            (JudgeItemKeys.InletEfficiency, Loc.T("ColInletEfficiencyHeader", "Inlet efficiency"), "%")
        };

        foreach (var definition in definitions)
        {
            var row = new ModelStepMatrixRow(definition.ItemKey, definition.Label, definition.Unit);
            foreach (var step in StepRows)
            {
                row.Cells.Add(new ModelStepMatrixCell(
                    step,
                    definition.ItemKey,
                    definition.Label,
                    definition.Unit));
            }
            StepMatrixRows.Add(row);
        }
    }
}
