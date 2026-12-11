using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// ModelSettingsViewModel 的「新建模板 / 保存后启用」部分（partial 拆分）。
/// </summary>
public partial class ModelSettingsViewModel
{
    public ObservableCollection<RecipeTemplate> RecipeTemplates { get; } = new();

    private void PopulateRecipeTemplates()
    {
        RecipeTemplates.Clear();
        foreach (var template in RecipeTemplateCatalog.Create())
            RecipeTemplates.Add(template);
    }

    /// <summary>从模板起一份新配方：保留结构，清空名称与编辑来源，标记为未保存。</summary>
    public string ApplyRecipeTemplate(RecipeTemplate template)
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ApplyModelToFields(template.Factory());
            EditingModelName = string.Empty;
        }
        finally
        {
            _isLoading = prevLoading;
        }

        SelectedModelRow = null;

        string candidate = BuildTemplateCandidate(template.Key);
        ModelName = candidate;
        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipeTemplateStarted",
            "Started recipe '{0}' from template '{1}'. Fill in the limits and save.",
            candidate,
            template.Name));
        return candidate;
    }

    private string BuildTemplateCandidate(string prefix)
    {
        string candidate = prefix;
        int suffix = 2;
        while (Models.Any(x => string.Equals(x.ModelName, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{prefix}-{suffix++}";
        return candidate;
    }

    // ── 保存后快捷启用 ─────────────────────────────────────────────────

    [ObservableProperty] private bool _showPostSaveActivateHint;
    [ObservableProperty] private string _postSaveRecipeName = string.Empty;

    public string PostSaveActivateHintText => Loc.F(
        "MsgRecipeSavedActivateHint",
        "Recipe '{0}' saved. Activate it for production now?",
        PostSaveRecipeName);

    /// <summary>保存成功后调用：非生产机种提示一键启用；切了机种或重新载入后自动消失。</summary>
    public void NotifySavedForActivation()
    {
        string savedName = ModelName.Trim();
        if (string.IsNullOrWhiteSpace(savedName)
            || string.Equals(savedName, ActiveModelName, StringComparison.OrdinalIgnoreCase))
        {
            ShowPostSaveActivateHint = false;
            return;
        }

        PostSaveRecipeName = savedName;
        ShowPostSaveActivateHint = true;
        OnPropertyChanged(nameof(PostSaveActivateHintText));
    }

    [RelayCommand]
    private void DismissPostSaveActivateHint() => ShowPostSaveActivateHint = false;
}
