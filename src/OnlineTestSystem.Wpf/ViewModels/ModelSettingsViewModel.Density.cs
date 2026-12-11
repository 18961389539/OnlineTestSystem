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

    public double StepRowHeight => IsComfortableDensity ? 62 : 54;

    public double TableInputHeight => IsComfortableDensity ? 28 : 26;

    public double RangeInputHeight => IsComfortableDensity ? 26 : 24;
}
