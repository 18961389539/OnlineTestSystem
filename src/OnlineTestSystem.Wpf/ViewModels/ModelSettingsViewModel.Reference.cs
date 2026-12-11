using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>一条待填入的参考范围（步骤 + 指标 + 上下限）。</summary>
public sealed record ReferenceFill(string Step, string Item, double Lo, double Hi);

/// <summary>
/// ModelSettingsViewModel 的「历史实测参考」部分（partial 拆分）。
/// 只读取最近 N 台实测记录做参考，填入后仍由工艺员人工复核再保存。
/// </summary>
public partial class ModelSettingsViewModel
{
    public bool CanUseReferenceData => _referenceData != null && IsEditingSavedRecipe;

    public async Task<ModelReferenceReport?> GetModelReferenceReportAsync(int sampleCount = 50)
    {
        if (_referenceData == null || string.IsNullOrWhiteSpace(EditingModelName)) return null;
        return await _referenceData.BuildAsync(EditingModelName, sampleCount);
    }

    /// <summary>把勾选的参考范围填入当前编辑区；只改限值，不动判定开关。</summary>
    public int ApplyReferenceFills(IReadOnlyCollection<ReferenceFill> fills)
    {
        int applied = 0;
        foreach (var fill in fills)
        {
            var row = StepRows.FirstOrDefault(r => r.Step == fill.Step);
            if (row == null || !row.IsRowEditable) continue;

            switch (fill.Item)
            {
                case JudgeItemKeys.Power: row.PowerLo = fill.Lo; row.PowerHi = fill.Hi; break;
                case JudgeItemKeys.Current: row.CurLo = fill.Lo; row.CurHi = fill.Hi; break;
                case JudgeItemKeys.Flow: row.QLo = fill.Lo; row.QHi = fill.Hi; break;
                case JudgeItemKeys.Vacuum: row.VacLo = fill.Lo; row.VacHi = fill.Hi; break;
                case JudgeItemKeys.InletPower: row.P2Lo = fill.Lo; row.P2Hi = fill.Hi; break;
                case JudgeItemKeys.InletEfficiency: row.EfficLo = fill.Lo; row.EfficHi = fill.Hi; break;
                default: continue;
            }
            applied++;
        }

        if (applied > 0)
        {
            SetDirty(true);
            RefreshRowChangeFlags();
            SetStatusNotice(Loc.F(
                "MsgReferenceApplied",
                "Applied {0} reference range(s). Review them before saving.",
                applied));
        }

        return applied;
    }
}
