using System.Text.Json;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的变更对比部分（partial 拆分）。
/// <para>
/// 每次载入配方时保存一份只读基线，保存前把它与当前表单做结构级比较。
/// 基线只在 <see cref="ApplyModelToFields"/> 里刷新，因此「载入 → 改动 → 放弃」不会留下脏基线。
/// </para>
/// </summary>
public partial class ModelSettingsViewModel
{
    private VacuumModelSetting? _baselineModel;

    /// <summary>当前表单相对载入基线的变更清单；空白新建也以实体默认值为基线。</summary>
    public IReadOnlyList<RecipeChange> GetPendingChanges()
        => RecipeDiffService.Compare(_baselineModel, BuildModelFromFields());

    /// <summary>表格行左侧高亮条：该行是否被改过。</summary>
    private void RefreshRowChangeFlags()
    {
        foreach (var row in StepRows)
            row.HasChanges = _baselineModel != null && RecipeDiffService.StepHasChanges(_baselineModel, row);
    }

    private void CaptureBaseline(VacuumModelSetting model)
    {
        _baselineModel = CloneModel(model);
        RefreshRowChangeFlags();
    }

    /// <summary>审计/历史快照只用于比较，深拷贝避免后续实体被就地修改。</summary>
    private static VacuumModelSetting CloneModel(VacuumModelSetting model)
    {
        string json = JsonSerializer.Serialize(model);
        var clone = JsonSerializer.Deserialize<VacuumModelSetting>(json) ?? new VacuumModelSetting();
        clone.EnsureStepLimits();
        return clone;
    }
}
