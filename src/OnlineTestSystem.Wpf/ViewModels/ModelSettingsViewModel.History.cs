using System.Text.Json;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>一条可回看/可载入的配方历史快照。</summary>
public sealed record RecipeHistoryEntry(
    DateTime Timestamp,
    string UserName,
    int ChangeCount,
    VacuumModelSetting Snapshot)
{
    public string ChangeCountText => Loc.F("MsgHistoryChangeCount", "{0} change(s)", ChangeCount);
}

/// <summary>
/// ModelSettingsViewModel 的历史版本部分（partial 拆分）。
/// <para>
/// 复用审计里的 BeforeJson / AfterJson 快照：保存配方时已经完整落库，
/// 这里只负责查询、反序列化与「载入编辑区预览」。载入永不直接写库。
/// </para>
/// </summary>
public partial class ModelSettingsViewModel
{
    public bool CanViewRecipeHistory => IsEditingSavedRecipe && _auditService != null;

    public async Task<IReadOnlyList<RecipeHistoryEntry>> GetRecipeHistoryAsync(int take = 20)
    {
        if (_auditService == null || string.IsNullOrWhiteSpace(EditingModelName))
            return Array.Empty<RecipeHistoryEntry>();

        var entries = await _auditService.QueryAsync(new AuditQuery(
            Action: AuditActions.SaveModel,
            MaxRows: Math.Max(take, 1),
            Target: EditingModelName));

        var result = new List<RecipeHistoryEntry>();
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.AfterJson)) continue;

            VacuumModelSetting? snapshot;
            try
            {
                snapshot = JsonSerializer.Deserialize<VacuumModelSetting>(entry.AfterJson);
            }
            catch (JsonException)
            {
                continue;
            }
            if (snapshot == null) continue;

            snapshot.EnsureStepLimits();
            int changeCount = CountChanges(entry.BeforeJson, snapshot);
            result.Add(new RecipeHistoryEntry(entry.Timestamp, LocalUser.DisplayNameFor(entry.UserName), changeCount, snapshot));
        }

        return result;
    }

    /// <summary>
    /// 把历史快照载入编辑区：标记为未保存，基线同时切成该快照，
    /// 这样用户点保存前的变更清单会显示「相对历史版本改了什么」。
    /// </summary>
    public void LoadRecipeSnapshot(VacuumModelSetting snapshot)
    {
        string targetName = EditingModelName;
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ApplyModelToFields(snapshot);
        }
        finally
        {
            _isLoading = prevLoading;
        }

        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgHistorySnapshotLoaded",
            "Loaded the history version of '{0}' into the editor (not saved).",
            string.IsNullOrWhiteSpace(targetName) ? EditingModelName : targetName));
    }

    private static int CountChanges(string? beforeJson, VacuumModelSetting after)
    {
        if (string.IsNullOrWhiteSpace(beforeJson)) return 0;
        try
        {
            var before = JsonSerializer.Deserialize<VacuumModelSetting>(beforeJson);
            return RecipeDiffService.Compare(before, after).Count;
        }
        catch (JsonException)
        {
            // 早期版本的快照可能不是完整 JSON：只展示时间与操作人，不阻断历史列表。
            return 0;
        }
    }
}
