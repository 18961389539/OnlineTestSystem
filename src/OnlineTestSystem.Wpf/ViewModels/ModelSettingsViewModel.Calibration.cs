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
/// ModelSettingsViewModel 的标定与保存部分（partial 拆分）。
/// </summary>
public partial class ModelSettingsViewModel
{
    private async Task<bool> PersistRecipeAsync()
    {
        var model = BuildModelFromFields();
        var beforeModel = await _repo.GetModelByNameAsync(model.ModelName);
        if (beforeModel != null)
            model.ModelName = beforeModel.ModelName;
        var audits = new List<AuditEntry>();
        if (_audit != null)
            audits.Add(_audit.Create(AuditActions.SaveModel, model.ModelName, beforeModel, model));

        try
        {
            await _repo.SaveModelConfigurationAsync(model, audits);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Save recipe configuration failed");
            SetStatusNotice(Loc.F("MsgSaveModelFailed", "Save failed: {0}", ex.Message));
            return false;
        }

        EditingModelName = model.ModelName;
        await QueryModelsAsync();
        if (SelectedModelRow != null)
        {
            _isLoading = true;
            try
            {
                ApplyModelToFields(SelectedModelRow);
            }
            finally
            {
                _isLoading = false;
            }
        }
        SetDirty(false);

        if (_audit != null && audits.Count > 0)
            await _audit.AnchorAsync(audits[^1]);
        return true;
    }

    private async Task<bool> WouldOverwriteSavedRecipeAsync()
    {
        string targetName = ModelName.Trim();
        if (string.IsNullOrWhiteSpace(targetName)
            || string.Equals(targetName, EditingModelName, StringComparison.OrdinalIgnoreCase))
            return false;

        return await _repo.GetModelByNameAsync(targetName) != null;
    }

    private void SetDirty(bool value)
    {
        if (IsDirty == value) return;
        IsDirty = value;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanActivateSelectedModel));
        OnPropertyChanged(nameof(ActivateBlockedReason));
        OnPropertyChanged(nameof(ActivateToolTipDetail));
    }
}
