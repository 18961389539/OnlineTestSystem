using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 指标矩阵的一个单元格：把某个步骤的某一项限值代理出来，
/// 让矩阵可以按「行 = 指标、列 = 步骤」重新排列，而不复制数据。
/// </summary>
public sealed partial class ModelStepMatrixCell : ObservableObject
{
    private readonly ModelStepRow _row;

    public ModelStepMatrixCell(ModelStepRow row, string itemKey, string metricLabel, string metricUnit)
    {
        _row = row;
        ItemKey = itemKey;
        MetricLabel = metricLabel;
        MetricUnit = metricUnit;
        StepLabel = row.Label;
        _row.PropertyChanged += OnRowChanged;
    }

    public ModelStepRow Row => _row;

    public string ItemKey { get; }

    public string MetricLabel { get; }

    public string MetricUnit { get; }

    /// <summary>供可访问性名称使用：步骤名 + 指标名。</summary>
    public string StepLabel { get; }

    public double Lo
    {
        get => GetLo();
        set
        {
            SetLo(value);
            OnPropertyChanged();
        }
    }

    public double Hi
    {
        get => GetHi();
        set
        {
            SetHi(value);
            OnPropertyChanged();
        }
    }

    public bool IsJudged
    {
        get => _row.IsJudged(ItemKey);
        set
        {
            SetJudged(value);
            OnPropertyChanged();
        }
    }

    public bool IsRowEditable => _row.IsRowEditable;

    /// <summary>矩阵重建时解除订阅，避免旧的单元格一直被行事件引用。</summary>
    public void Detach() => _row.PropertyChanged -= OnRowChanged;

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Lo));
        OnPropertyChanged(nameof(Hi));
        OnPropertyChanged(nameof(IsJudged));
        OnPropertyChanged(nameof(IsRowEditable));
    }

    private double GetLo() => ItemKey switch
    {
        JudgeItemKeys.Power => _row.PowerLo,
        JudgeItemKeys.Current => _row.CurLo,
        JudgeItemKeys.Flow => _row.QLo,
        JudgeItemKeys.Vacuum => _row.VacLo,
        JudgeItemKeys.InletPower => _row.P2Lo,
        JudgeItemKeys.InletEfficiency => _row.EfficLo,
        _ => 0
    };

    private double GetHi() => ItemKey switch
    {
        JudgeItemKeys.Power => _row.PowerHi,
        JudgeItemKeys.Current => _row.CurHi,
        JudgeItemKeys.Flow => _row.QHi,
        JudgeItemKeys.Vacuum => _row.VacHi,
        JudgeItemKeys.InletPower => _row.P2Hi,
        JudgeItemKeys.InletEfficiency => _row.EfficHi,
        _ => 0
    };

    private void SetLo(double value)
    {
        switch (ItemKey)
        {
            case JudgeItemKeys.Power: _row.PowerLo = value; break;
            case JudgeItemKeys.Current: _row.CurLo = value; break;
            case JudgeItemKeys.Flow: _row.QLo = value; break;
            case JudgeItemKeys.Vacuum: _row.VacLo = value; break;
            case JudgeItemKeys.InletPower: _row.P2Lo = value; break;
            case JudgeItemKeys.InletEfficiency: _row.EfficLo = value; break;
        }
    }

    private void SetHi(double value)
    {
        switch (ItemKey)
        {
            case JudgeItemKeys.Power: _row.PowerHi = value; break;
            case JudgeItemKeys.Current: _row.CurHi = value; break;
            case JudgeItemKeys.Flow: _row.QHi = value; break;
            case JudgeItemKeys.Vacuum: _row.VacHi = value; break;
            case JudgeItemKeys.InletPower: _row.P2Hi = value; break;
            case JudgeItemKeys.InletEfficiency: _row.EfficHi = value; break;
        }
    }

    private void SetJudged(bool value)
    {
        switch (ItemKey)
        {
            case JudgeItemKeys.Power: _row.JudgesPower = value; break;
            case JudgeItemKeys.Current: _row.JudgesCurrent = value; break;
            case JudgeItemKeys.Flow: _row.JudgesFlow = value; break;
            case JudgeItemKeys.Vacuum: _row.JudgesVacuum = value; break;
            case JudgeItemKeys.InletPower: _row.JudgesInletPower = value; break;
            case JudgeItemKeys.InletEfficiency: _row.JudgesEfficiency = value; break;
        }
    }
}

/// <summary>指标矩阵的一行：一个指标 + 各步骤的单元格。</summary>
public sealed class ModelStepMatrixRow
{
    public ModelStepMatrixRow(string itemKey, string label, string unit)
    {
        ItemKey = itemKey;
        Label = label;
        Unit = unit;
    }

    public string ItemKey { get; }

    public string Label { get; }

    public string Unit { get; }

    public ObservableCollection<ModelStepMatrixCell> Cells { get; } = new();
}
