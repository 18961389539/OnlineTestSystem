using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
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

    partial void OnTargetYieldChanged(double value)
    {
        // 目标基准只影响展示，不需要重新查库
        if (_summary == null) return;
        ApplyBuckets(_summary);
        ApplyComparisons(_summary.Comparisons);
        // 目标良率直接决定结论卡的语义色档（达目标=关注，未达=风险），必须一起重算。
        RefreshConclusion();
    }

    partial void OnTargetCpkChanged(double value)
    {
        if (_summary != null) ApplyComparisons(_summary.Comparisons);
    }

    private void TriggerRefresh()
    {
        if (!_ready) return;
        _ = RefreshAsync();
    }

    public void Dispose()
    {
        CancelRefresh();
        App.LanguageChanged -= OnLanguageChanged;
    }
}
