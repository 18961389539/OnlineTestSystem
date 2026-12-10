using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的限值复制部分（partial 拆分）。
/// </summary>
public partial class ModelSettingsViewModel
{
    public bool CanCopyLimits =>
        LimitCopySource != null
        && LimitCopyTarget != null
        && !ReferenceEquals(LimitCopySource, LimitCopyTarget);

    /// <summary>把源步骤的六组限值与判定开关拷到目标步骤（启用/时长/孔径不动）。</summary>
    [RelayCommand]
    public void CopyLimits()
    {
        if (!CanCopyLimits) return;

        var source = LimitCopySource!;
        var target = LimitCopyTarget!;
        target.CopyLimitsFrom(source);

        // 行属性变化不经过 VM 的 PropertyChanged，脏标记要手动置。
        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgLimitsCopied",
            "Copied limits from '{0}' to '{1}'.",
            source.Label,
            target.Label));
    }
}
