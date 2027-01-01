using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的「一句话结论」部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// <para>
/// 结论只由 <see cref="ApplySummary"/> 与目标良率变化触发重算，规则全部在
/// <see cref="QualityConclusionBuilder"/> 里（纯函数、可单测），这里只负责持有与转发。
/// </para>
/// </summary>
public sealed partial class QualityStatsViewModel
{
    private QualityConclusion? _conclusion;

    /// <summary>一句话结论。数据未就绪时是 <see cref="QualityConclusion.Empty"/>，界面按空态隐藏。</summary>
    public QualityConclusion Conclusion => _conclusion ?? QualityConclusion.Empty;

    /// <summary>有结论可显示（标题非空）。</summary>
    public bool HasConclusion => !string.IsNullOrEmpty(Conclusion.Headline);

    /// <summary>有可展开的补充说明（过程能力、处置建议）。没有时不占高度。</summary>
    public bool HasConclusionDetail => !string.IsNullOrEmpty(Conclusion.Detail);

    /// <summary>结论重算。目标良率变了也要重算——它决定卡片的语义色档。</summary>
    private void RefreshConclusion()
    {
        _conclusion = QualityConclusionBuilder.Build(_summary, ItemLabel, TargetYield, TargetCpk);
        OnPropertyChanged(nameof(Conclusion));
        OnPropertyChanged(nameof(HasConclusion));
        OnPropertyChanged(nameof(HasConclusionDetail));
    }

    /// <summary>结论卡上的「查看 NG 明细」：直接钻到造成这条结论的那一项。</summary>
    [RelayCommand]
    private Task DrillDownTopNgAsync()
    {
        string? key = Conclusion.TopNgKey;
        if (string.IsNullOrEmpty(key)) return Task.CompletedTask;

        var item = NgReasons.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
        if (item is null) return Task.CompletedTask;

        return DrillDownNgReasonAsync(item);
    }
}
