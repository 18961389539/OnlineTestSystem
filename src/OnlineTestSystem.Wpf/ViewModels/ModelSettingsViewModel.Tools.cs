using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// 限值表上方的辅助区（说明、执行顺序、预演、变更记录、历史参考、配方对比、限值复制）。
/// 默认折叠，把纵向空间留给表格/矩阵；这是查看偏好，不写入配方、不标脏。
/// </summary>
public partial class ModelSettingsViewModel
{
    [ObservableProperty] private bool _showStepTools;

    partial void OnShowStepToolsChanged(bool value)
        => OnPropertyChanged(nameof(StepToolsToggleText));

    public string StepToolsToggleText => ShowStepTools
        ? Loc.T("BtnHideStepTools", "Hide notes & tools")
        : Loc.T("BtnShowStepTools", "Show notes & tools");

    [RelayCommand]
    private void ToggleStepTools() => ShowStepTools = !ShowStepTools;
}
