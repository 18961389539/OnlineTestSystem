using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// QualityStatsViewModel 的洞察与能力联动部分（partial 拆分，主文件为 QualityStatsViewModel.cs）。
/// </summary>
public sealed partial class QualityStatsViewModel
{
    private async Task EnsureInsightsAsync()
    {
        if (Insights == null) return;

        try
        {
            await Insights.EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality insight load failed");
        }
    }

    private async Task EnsureAdvancedAsync()
    {
        if (Advanced == null) return;

        try
        {
            await Advanced.EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality advanced analysis load failed");
        }
    }

    private async Task EnsureSpcAsync()
    {
        if (Spc == null) return;

        try
        {
            await Spc.EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality SPC analysis load failed");
        }
    }

    private async Task EnsureCurveAsync()
    {
        if (Curve == null) return;

        try
        {
            await Curve.EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quality curve analysis load failed");
        }
    }

    partial void OnTargetYieldChanged(double value)
    {
        if (_restoringTargets) return;

        double normalized = NormalizeTargetYield(value);
        if (!double.IsFinite(value) || Math.Abs(normalized - value) > 1e-9)
        {
            TargetYield = normalized; // 越界输入拉回合法区间，内层赋值继续完成后续刷新
            return;
        }

        PersistTargets();
        // 目标基准只影响展示，不需要重新查库
        if (_summary == null) return;
        ApplyBuckets(_summary);
        ApplyComparisons(_summary.Comparisons);
        // 目标良率直接决定结论卡的语义色档（达目标=关注，未达=风险），必须一起重算。
        RefreshConclusion();
    }

    partial void OnTargetCpkChanged(double value)
    {
        if (_restoringTargets) return;

        double normalized = NormalizeTargetCpk(value);
        if (!double.IsFinite(value) || Math.Abs(normalized - value) > 1e-9)
        {
            TargetCpk = normalized;
            return;
        }

        PersistTargets();
        RebuildCapabilityLegend();
        if (_summary == null) return;
        // 目标 Cpk 决定能力判级与结论补充，必须与基准对比一起重算。
        ApplyCapability(_summary);
        ApplyComparisons(_summary.Comparisons);
        RefreshConclusion();
    }

    private void PersistTargets()
    {
        _targetStore?.Write(new QualityTargets(TargetYield, TargetCpk));
    }

    /// <summary>筛选控件连续变化时的合并窗口：300ms 内的多次变更只触发一次查询。</summary>
    internal const int FilterDebounceMilliseconds = 300;
    private CancellationTokenSource? _debounceCts;

    private void TriggerRefresh()
    {
        if (!_ready || _suppressAutoRefresh) return;
        CancelDebounce();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        _ = DebouncedRefreshAsync(cts);
    }

    private async Task DebouncedRefreshAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(FilterDebounceMilliseconds, cts.Token);
        }
        catch (OperationCanceledException)
        {
            cts.Dispose();
            return;
        }

        if (!ReferenceEquals(_debounceCts, cts))
        {
            cts.Dispose();
            return;
        }

        _debounceCts = null;
        cts.Dispose();
        await RefreshAsync();
    }

    private void CancelDebounce()
    {
        var cts = _debounceCts;
        _debounceCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        CancelDebounce();
        CancelRefresh();
        App.LanguageChanged -= OnLanguageChanged;
    }
}
