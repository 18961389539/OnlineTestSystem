using CommunityToolkit.Mvvm.ComponentModel;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 配方表显示密度。只是查看偏好，不写入配方、不标脏。
/// 舒适模式适合工控触摸屏，紧凑模式适合 1366×768 下尽量一屏放下。
/// </summary>
public partial class ModelSettingsViewModel
{
    [ObservableProperty] private bool _isComfortableDensity = true;

    partial void OnIsComfortableDensityChanged(bool value)
    {
        OnPropertyChanged(nameof(StepRowHeight));
        OnPropertyChanged(nameof(TableInputHeight));
        OnPropertyChanged(nameof(RangeInputHeight));
    }

    // 舒适档面向无鼠标键盘的工控触摸屏：两行限值输入各 30 高 + 2px 间距仍能放进 70 行高
    public double StepRowHeight => IsComfortableDensity ? 70 : 54;

    public double TableInputHeight => IsComfortableDensity ? 34 : 26;

    public double RangeInputHeight => IsComfortableDensity ? 30 : 24;
}
