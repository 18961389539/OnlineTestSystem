using CommunityToolkit.Mvvm.ComponentModel;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>校准页“孔径 → 真空度系数”的一行可编辑数据。</summary>
public partial class CalibrationHoleFactorRow : ObservableObject
{
    [ObservableProperty] private double _holeSizeMm;
    [ObservableProperty] private double _factor = 1.0;
}
