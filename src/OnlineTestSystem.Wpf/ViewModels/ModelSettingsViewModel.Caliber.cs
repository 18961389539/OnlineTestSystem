using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的「高级 / 兼容口径」部分（partial 拆分，主文件为 ModelSettingsViewModel.cs）。
/// <para>
/// 兼容旧版真空口径、直流电压阈值与倍率这三项，绝大多数机种都不需要改，
/// 但一旦被改过，界面必须<b>主动说明</b>——把它们折叠起来又不提示，
/// 等于把"这个机种的换算口径不是默认值"藏进了看不见的地方。
/// </para>
/// </summary>
public sealed partial class ModelSettingsViewModel
{
    /// <summary>
    /// 实体默认值样本：判断"是否被改过"以它为准，而不是在界面层另抄一份常量——
    /// 以后实体默认值调整时，这里的判定会自动跟着变，不会出现两套真相。
    /// </summary>
    private static readonly VacuumModelSetting CaliberDefaults = new();

    /// <summary>高级口径区是否展开。默认折叠，出现非默认值或切换机种时自动展开。</summary>
    [ObservableProperty] private bool _isCaliberExpanded;

    private bool _caliberWasCustom;

    /// <summary>兼容旧版真空口径（负压/3）被改动过。</summary>
    public bool HasCustomLegacyVacuum => LegacyDivideMaxHBy3 != CaliberDefaults.LegacyDivideMaxHBy3;

    /// <summary>直流阈值或串联倍率被改动过。</summary>
    public bool HasCustomDcSettings =>
        Math.Abs(DcVoltageThreshold - CaliberDefaults.DcVoltageThreshold) > 1e-9
        || Math.Abs(DcSeriesMultiplier - CaliberDefaults.DcSeriesMultiplier) > 1e-9;

    /// <summary>任一项非默认 = 这个机种的口径与默认值不同，界面上要打「已自定义」。</summary>
    public bool HasCustomCaliber => HasCustomLegacyVacuum || HasCustomDcSettings;

    /// <summary>
    /// 重新计算口径状态。<paramref name="forceExpand"/> 用于切换机种 / 载入配方：
    /// 那种场景下用户还没看到折叠区里的内容，必须展开给他看。
    /// </summary>
    public void RefreshCaliberState(bool forceExpand = false)
    {
        bool custom = HasCustomCaliber;

        // 只在"从默认变成自定义"或明确要求时展开：用户自己收起后就别跟他抢。
        if (custom && (forceExpand || !_caliberWasCustom)) IsCaliberExpanded = true;
        _caliberWasCustom = custom;

        OnPropertyChanged(nameof(HasCustomLegacyVacuum));
        OnPropertyChanged(nameof(HasCustomDcSettings));
        OnPropertyChanged(nameof(HasCustomCaliber));
    }

    /// <summary>高级口径区的展开 / 收起（界面用按钮驱动，与 <see cref="IsCaliberExpanded"/> 双向一致）。</summary>
    [RelayCommand]
    private void ToggleCaliber() => IsCaliberExpanded = !IsCaliberExpanded;

    /// <summary>当前编辑的机种就是生产中机种：保存会立即改变主测试台的判定口径。</summary>
    public bool IsEditingActiveModel =>
        !string.IsNullOrWhiteSpace(EditingModelName)
        && string.Equals(EditingModelName, ActiveModelName, StringComparison.OrdinalIgnoreCase);

    /// <summary>编辑区顶部的影响提示是否显示。</summary>
    public bool ShowActiveModelImpactHint => IsEditingActiveModel;
}
