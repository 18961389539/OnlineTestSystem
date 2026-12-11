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
/// ModelSettingsViewModel 的配方增删改查部分（partial 拆分）。
/// </summary>
public partial class ModelSettingsViewModel
{
    [RelayCommand]
    public async Task QueryModelsAsync()
    {
        string? selectedName = string.IsNullOrWhiteSpace(EditingModelName)
            ? SelectedModelRow?.ModelName
            : EditingModelName;
        var list = await _repo.GetAllModelsAsync();
        Models.Clear();
        foreach (var item in list) Models.Add(item);
        SelectedModelRow = Models.FirstOrDefault(x =>
            string.Equals(x.ModelName, selectedName, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<bool> SaveModelAsync(bool allowOverwrite = false)
    {
        if (!ValidateModelFields(out var error)) { SetStatusNotice(error); return false; }
        if (!allowOverwrite && await WouldOverwriteSavedRecipeAsync())
        {
            SetStatusNotice(
                Loc.F("MsgOverwriteModelConfirmationRequired",
                    "Recipe '{0}' already exists. Confirm overwrite before saving.",
                    ModelName.Trim()));
            return false;
        }
        if (!await PersistRecipeAsync()) return false;
        SetStatusNotice(Loc.F("MsgModelSaved", "Saved model: {0}", ModelName.Trim()));
        return true;
    }

    [RelayCommand]
    public async Task<bool> DeleteSelectedModelAsync()
    {
        if (SelectedModelRow == null) return false;
        string deletedName = SelectedModelRow.ModelName;
        int deletedId = SelectedModelRow.Id;
        var before = await _repo.GetModelByNameAsync(deletedName);
        var audit = _audit?.Create(AuditActions.DeleteModel, deletedName, before);

        try
        {
            if (!await _repo.DeleteModelWithAuditAsync(deletedId, audit))
                return false;
        }
        catch (OnlineTestSystem.Core.Services.TestConfigurationException ex)
        {
            Log.Warning(ex, "Blocked deleting last model {Model}", deletedName);
            SetStatusNotice(Loc.T("MsgDeleteLastModelBlocked", "At least one test model must remain configured."));
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Delete model {Model} failed", deletedName);
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message));
            return false;
        }

        await QueryModelsAsync();
        ActiveModelName = (await _repo.GetRuntimeSettingsAsync()).ActiveModelName;
        if (string.Equals(ModelName.Trim(), deletedName, StringComparison.OrdinalIgnoreCase))
        {
            var active = await _repo.GetActiveModelAsync();
            _isLoading = true;
            try
            {
                ApplyModelToFields(active);
                SetDirty(false);
            }
            finally
            {
                _isLoading = false;
            }
        }
        SetStatusNotice(Loc.F("MsgModelDeleted", "Deleted model: {0}", deletedName));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    [RelayCommand]
    public async Task<bool> ActivateSelectedModelAsync()
    {
        if (SelectedModelRow == null)
        {
            SetStatusNotice(Loc.T("MsgModelSelectRequired", "Select a recipe first."));
            return false;
        }

        if (IsDirty)
        {
            SetStatusNotice(Loc.T("MsgSaveRecipeBeforeActivate",
                "Save or discard the recipe edits before activating it."));
            return false;
        }

        string modelName = SelectedModelRow.ModelName;
        if (string.Equals(modelName, ActiveModelName, StringComparison.OrdinalIgnoreCase))
        {
            SetStatusNotice(Loc.F("MsgModelAlreadyActive", "Recipe '{0}' is already active.", modelName));
            return false;
        }

        var before = await _repo.GetRuntimeSettingsAsync();
        var after = await _repo.GetRuntimeSettingsAsync();
        after.ActiveModelName = modelName;
        var audit = _audit?.Create(AuditActions.ActivateModel, modelName, before, after);

        try
        {
            await _repo.ActivateModelWithAuditAsync(modelName, audit);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Activate model {Model} failed", modelName);
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message));
            return false;
        }

        ActiveModelName = modelName;
        ShowPostSaveActivateHint = false;
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        SetStatusNotice(Loc.F("MsgModelSelected", "Selected active model: {0}", modelName));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
        return true;
    }

    public bool LoadSelectedModelForEditing(bool discardUnsavedChanges = false)
    {
        if (SelectedModelRow == null) return false;
        if (IsDirty && !discardUnsavedChanges) return false;
        if (!IsDirty
            && string.Equals(EditingModelName, SelectedModelRow.ModelName, StringComparison.OrdinalIgnoreCase))
            return true;

        _isLoading = true;
        try
        {
            ApplyModelToFields(SelectedModelRow);
            SetDirty(false);
        }
        finally
        {
            _isLoading = false;
        }

        SetStatusNotice(Loc.F(
            "MsgModelLoadedForEditing",
            "Loaded '{0}' for editing. Active production recipe remains '{1}'.",
            EditingModelName,
            ActiveModelName));
        return true;
    }

    public void RestoreSelectionToEditingModel()
    {
        var editing = Models.FirstOrDefault(x =>
            string.Equals(x.ModelName, EditingModelName, StringComparison.OrdinalIgnoreCase));
        SelectedModelRow = editing;
    }

    public async Task DiscardChangesAsync() => await LoadAsync();

    public async Task<bool> DiscardEditingChangesAsync()
    {
        _isLoading = true;
        try
        {
            var model = await _repo.GetModelByNameAsync(EditingModelName)
                        ?? await _repo.GetActiveModelAsync();
            ApplyModelToFields(model);
            await QueryModelsAsync();
            SetDirty(false);
        }
        finally
        {
            _isLoading = false;
        }

        SetStatusNotice(Loc.F("MsgRecipeChangesDiscarded", "Discarded unsaved changes to '{0}'.", EditingModelName));
        return true;
    }

    public string CopyForNew()
    {
        string sourceName = string.IsNullOrWhiteSpace(EditingModelName)
            ? ModelName.Trim()
            : EditingModelName;
        if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "MODEL";

        string candidate = sourceName + "-COPY";
        int suffix = 2;
        while (Models.Any(x => string.Equals(x.ModelName, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"{sourceName}-COPY-{suffix++}";

        SelectedModelRow = null;
        ModelName = candidate;
        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipeCopiedForNew",
            "Copied recipe values to '{0}'. Edit the name and save to create it.",
            candidate));
        return candidate;
    }

    /// <summary>
    /// 从实体默认值起一份空白配方。
    /// 与 <see cref="CopyForNew"/> 的区别：复制会把当前配方的全部限值与口径一起带过去，
    /// 空白新建则回到默认值（默认只启用全开与全闭），适合从零配一个新机种。
    /// </summary>
    public string NewBlankRecipe()
    {
        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ApplyModelToFields(new VacuumModelSetting());
            EditingModelName = string.Empty;
        }
        finally
        {
            _isLoading = prevLoading;
        }

        SelectedModelRow = null;

        string candidate = "NEW-RECIPE";
        int suffix = 2;
        while (Models.Any(x => string.Equals(x.ModelName, candidate, StringComparison.OrdinalIgnoreCase)))
            candidate = $"NEW-RECIPE-{suffix++}";
        ModelName = candidate;

        SetDirty(true);
        SetStatusNotice(Loc.F(
            "MsgRecipeStartedBlank",
            "Started a blank recipe '{0}'. Fill it in and save to create it.",
            candidate));
        return candidate;
    }

    // ── 限值复制 ───────────────────────────────────────────────────────
    // 效率 1/2/3 往往只有孔径不同、六组限值是同一套，逐格重填要 18 个数字。
}
