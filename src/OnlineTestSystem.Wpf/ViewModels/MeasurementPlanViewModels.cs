using CommunityToolkit.Mvvm.ComponentModel;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 中栏测量区的一行：绑定“步骤 × 指标”。
/// 行集合来自当前配方的执行计划；本类只承载界面展示所需的文案、限值与实时值。
/// </summary>
public partial class MeasurementItemViewModel : ObservableObject
{
    public MeasurementItemViewModel(
        string step,
        string itemKey,
        string label,
        string unit,
        string upper,
        string lower)
    {
        Step = step;
        ItemKey = itemKey;
        Label = label;
        Unit = unit;
        Upper = upper;
        Lower = lower;
    }

    public string Step { get; }

    public string ItemKey { get; }

    public string Label { get; }

    public string Upper { get; }

    public string Lower { get; }

    /// <summary>单位随配方单位（风量/真空度）变化，配方切换或语言刷新时由 ViewModel 更新。</summary>
    [ObservableProperty] private string _unit;

    /// <summary>实测值与判定状态；未执行或未判定时为 Empty（显示 —），仅测量模式为 NotTested。</summary>
    [ObservableProperty] private MeasuredField _value = MeasuredField.Empty;
}

/// <summary>中栏测量区的一个步骤分组（按配方执行顺序展示）。</summary>
public sealed class MeasurementGroupViewModel
{
    public MeasurementGroupViewModel(string step, string title, IReadOnlyList<MeasurementItemViewModel> items)
    {
        Step = step;
        Title = title;
        Items = items;
    }

    public string Step { get; }

    public string Title { get; }

    public IReadOnlyList<MeasurementItemViewModel> Items { get; }
}
