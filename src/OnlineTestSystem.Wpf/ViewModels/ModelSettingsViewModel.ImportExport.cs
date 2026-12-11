using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的单配方导入部分（partial 拆分）。
/// 导入不直接写库：先载入编辑区、标脏，用户确认后再走正常保存，
/// 这样校验、审计、运行时重载全部复用同一条路径。
/// </summary>
public partial class ModelSettingsViewModel
{
    /// <summary>配方/工艺卡导出留审计：与配置包导出一致，谁在什么时候带走了哪份工艺参数可追溯。</summary>
    public async Task LogRecipeArtifactExportAsync(string fileName)
    {
        if (_audit == null) return;
        await _audit.LogAsync(
            AuditActions.ExportConfigPackage,
            EditingModelName,
            detail: fileName);
    }

    /// <summary>
    /// 载入导入文件。
    /// <paramref name="overwriteExisting"/> 为 true 时把基线设为库里现有配方，
    /// 保存前的变更清单才能显示「导入文件相对现配方改了什么」。
    /// </summary>
    public async Task ApplyImportedRecipeAsync(VacuumModelSetting recipe, bool overwriteExisting)
    {
        var existing = overwriteExisting
            ? await _repo.GetModelByNameAsync(recipe.ModelName)
            : null;

        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ApplyModelToFields(recipe);
            if (!overwriteExisting) EditingModelName = string.Empty;
        }
        finally
        {
            _isLoading = prevLoading;
        }

        if (existing != null) CaptureBaseline(existing);
        SelectedModelRow = overwriteExisting
            ? Models.FirstOrDefault(x =>
                string.Equals(x.ModelName, recipe.ModelName, StringComparison.OrdinalIgnoreCase))
            : null;

        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipeImported",
            "Loaded recipe '{0}' from file. Review it and save.",
            recipe.ModelName));
    }
}
