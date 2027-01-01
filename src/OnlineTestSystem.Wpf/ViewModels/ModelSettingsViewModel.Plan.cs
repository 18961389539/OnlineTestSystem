using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using Serilog;


namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的执行计划预演部分（partial 拆分）。
/// </summary>
public partial class ModelSettingsViewModel
{
    private IoChannelMapping _ioMap = IoChannelMapping.Default;

    [RelayCommand]
    private void TogglePlanPreview() => ShowPlanPreview = !ShowPlanPreview;

    /// <summary>
    /// 从当前表格行重建计划，而不是从已保存的配方 —— 用户边改边能看到结果。
    /// 时长与通道走 <see cref="TestSteps"/> 的共享映射，与引擎同源。
    /// </summary>
    private void RefreshPlan()
    {
        var rows = new List<StepPlanRow>();
        var skipped = new List<string>();
        int total = 0;
        // 与引擎同源：未启用效率2/3 的两孔位机型按 Y3/Y4 实机组合显示，避免预演与实际动作分叉。
        bool twoHole = !StepRows.Any(row => row.IsEnabled
            && (string.Equals(row.Step, TestSteps.Eta2, StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.Step, TestSteps.Eta3, StringComparison.OrdinalIgnoreCase)));

        foreach (var row in StepRows)
        {
            if (!row.IsEnabled)
            {
                skipped.Add(row.Label);
                continue;
            }

            total += row.Time;
            string channels = string.Join(" ", TestSteps.Channels(row.Step, _ioMap, twoHole).Select(c =>
                $"{c.Channel}{(c.On ? Loc.T("LblChannelOn", "On") : Loc.T("LblChannelOff", "Off"))}"));

            rows.Add(new StepPlanRow(
                rows.Count + 1,
                row.Label,
                channels,
                $"{row.Time}s",
                row.HasHole && row.Hole > 0 ? $"Ø{row.Hole:0.##}" : "—",
                Loc.F("ModelStepJudgeCount", "Judges {0}", row.JudgeCount)));
        }

        PlanSteps.Clear();
        foreach (var item in rows) PlanSteps.Add(item);
        PlanSummaryText = Loc.F("PlanSummary", "{0} steps · about {1}s", rows.Count, total);
        HasSkippedSteps = skipped.Count > 0;
        PlanSkippedText = HasSkippedSteps
            ? Loc.F("PlanSkipped", "Skipped: {0}", string.Join(" · ", skipped))
            : string.Empty;
    }
}
