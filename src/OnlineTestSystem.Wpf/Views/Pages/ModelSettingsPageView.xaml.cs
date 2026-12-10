using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class ModelSettingsPageView : UserControl
{
    public Func<bool>? EnsureAdminUnlocked { get; set; }
    public Func<bool>? EnsureActivationUnlocked { get; set; }
    public Func<Task>? OnModelSettingsCommittedAsync { get; set; }
    private bool _restoringSelection;

    public ModelSettingsPageView()
    {
        InitializeComponent();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(CopyRecipeAsync, Loc.T("ActCopyRecipe", "Copying recipe"));

    private async Task CopyRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (!EnsureInputsValid()) return;

        vm.CopyForNew();
        ModelNameBox.Focus();
        ModelNameBox.SelectAll();
        UiNotifier.Info(vm.StatusNotice);
        await Task.CompletedTask;
    }

    private void OnNewBlankClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(NewBlankRecipeAsync, Loc.T("ActNewBlankRecipe", "Creating blank recipe"));

    private async Task NewBlankRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (!EnsureInputsValid()) return;

        vm.NewBlankRecipe();
        ModelNameBox.Focus();
        ModelNameBox.SelectAll();
        UiNotifier.Info(vm.StatusNotice);
        await Task.CompletedTask;
    }

    private void OnDiscardClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(DiscardRecipeAsync, Loc.T("ActDiscardRecipe", "Discarding recipe changes"));

    private async Task DiscardRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm || !vm.IsDirty) return;
        var confirm = UiNotifier.ShowDialog(
            Window.GetWindow(this),
            Loc.F(
                "MsgConfirmDiscardRecipeEdits",
                "Discard all unsaved changes to recipe '{0}'?",
                vm.EditingModelName),
            Loc.T("TitleDiscardChanges", "Discard Changes"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        if (await vm.DiscardEditingChangesAsync())
            UiNotifier.Info(vm.StatusNotice);
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(SaveRecipeAsync, Loc.T("ActSaveRecipe", "Saving recipe"));

    private async Task SaveRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (!EnsureInputsValid()) return;
        bool allowOverwrite = vm.WillOverwriteAnotherRecipe;
        if (allowOverwrite && !ConfirmOverwriteIfNeeded(vm)) return;
        if (await vm.SaveModelAsync(allowOverwrite))
        {
            UiNotifier.Success(vm.StatusNotice);
            await ReloadAfterCommitAsync();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(vm.ModelName))
            {
                ModelNameBox.BringIntoView();
                ModelNameBox.Focus();
            }
            UiNotifier.Warning(vm.StatusNotice);
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(DeleteRecipeAsync, Loc.T("ActDeleteRecipe", "Deleting recipe"));

    private async Task DeleteRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm || vm.SelectedModelRow == null) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        var confirm = UiNotifier.ShowDialog(
            Window.GetWindow(this),
            Loc.F("MsgConfirmDeleteModel", "Confirm delete model '{0}'?", vm.SelectedModelRow.ModelName),
            Loc.T("TitleConfirm", "Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        if (await vm.DeleteSelectedModelAsync())
        {
            UiNotifier.Info(vm.StatusNotice);
            await ReloadAfterCommitAsync();
        }
        else
            UiNotifier.Warning(vm.StatusNotice);
    }

    private void OnActivateClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ActivateFromButtonAsync, Loc.T("ActActivateRecipe", "Activating recipe"));

    private async Task ActivateFromButtonAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        await ActivateSelectedAsync(vm);
    }

    private void OnRecipeListDoubleClick(object sender, MouseButtonEventArgs e)
        => AsyncHandler.Run(() => ActivateFromRowAsync(e), Loc.T("ActActivateRecipe", "Activating recipe"));

    private async Task ActivateFromRowAsync(MouseButtonEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || vm.SelectedModelRow == null) return;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not VacuumModelSetting clicked
            || !ReferenceEquals(clicked, vm.SelectedModelRow))
            return;

        await ActivateSelectedAsync(vm);
    }

    private void OnRecipeListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringSelection || DataContext is not ModelSettingsViewModel vm || vm.SelectedModelRow == null)
            return;
        if (string.Equals(
                vm.EditingModelName,
                vm.SelectedModelRow.ModelName,
                StringComparison.OrdinalIgnoreCase))
            return;

        bool hasInputErrors = HasInvalidInputs();
        if (vm.IsDirty || hasInputErrors)
        {
            var discard = UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F(
                    "MsgDiscardRecipeEditsForSelection",
                    "Recipe '{0}' has unsaved changes. Discard them and load '{1}' for editing?",
                    vm.EditingModelName,
                    vm.SelectedModelRow.ModelName),
                Loc.T("TitleDiscardChanges", "Discard Changes"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (discard != MessageBoxResult.Yes)
            {
                _restoringSelection = true;
                try
                {
                    vm.RestoreSelectionToEditingModel();
                }
                finally
                {
                    _restoringSelection = false;
                }
                return;
            }
        }

        vm.LoadSelectedModelForEditing(discardUnsavedChanges: vm.IsDirty || hasInputErrors);
    }

    private async Task ActivateSelectedAsync(ModelSettingsViewModel vm)
    {
        if (!EnsureInputsValid()) return;
        if (!vm.CanActivateSelectedModel)
        {
            if (vm.IsDirty)
                UiNotifier.Warning(Loc.T(
                    "MsgSaveRecipeBeforeActivate",
                    "Save or discard the recipe edits before activating it."));
            return;
        }
        if (EnsureActivationUnlocked != null && !EnsureActivationUnlocked()) return;

        var selected = vm.SelectedModelRow!;
        var confirm = UiNotifier.ShowDialog(
            Window.GetWindow(this),
            Loc.F(
                "MsgConfirmActivateModel",
                "Activate recipe '{0}' for production? New tests will use this recipe.",
                selected.ModelName),
            Loc.T("TitleConfirm", "Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        if (await vm.ActivateSelectedModelAsync())
        {
            UiNotifier.Success(vm.StatusNotice);
            await ReloadAfterCommitAsync();
        }
    }

    private bool ConfirmOverwriteIfNeeded(ModelSettingsViewModel vm)
    {
        return UiNotifier.ShowDialog(
                   Window.GetWindow(this),
                   Loc.F(
                       "MsgConfirmOverwriteModel",
                       "Recipe '{0}' already exists. Overwrite all of its parameters with the current form?",
                       vm.ModelName.Trim()),
                   Loc.T("TitleOverwriteRecipe", "Overwrite Recipe"),
                   MessageBoxButton.YesNo,
                   MessageBoxImage.Warning,
                   MessageBoxResult.No)
               == MessageBoxResult.Yes;
    }

    public bool HasInvalidInputs() => FindFirstInvalidInput(out _, out _);

    /// <summary>
    /// 检查输入框是否合法；不合法时把焦点送到出错的那一格，并通过 <paramref name="message"/> 返回文案。
    /// 文案由调用方决定怎么提示——目前一律走 toast，状态栏不再重复同一条消息。
    /// </summary>
    public bool EnsureInputsValidForSave(out string message)
    {
        if (!FindFirstInvalidInput(out var invalidElement, out var fieldLabel))
        {
            message = string.Empty;
            return true;
        }

        FocusInvalidInput(invalidElement);
        message = string.IsNullOrWhiteSpace(fieldLabel)
            ? Loc.T("MsgRecipeInputInvalid", "Fix the highlighted numeric fields before continuing.")
            : Loc.F("MsgRecipeFieldInvalid", "Check '{0}': fix the highlighted numeric field before continuing.", fieldLabel);
        return false;
    }

    private bool FindFirstInvalidInput(out DependencyObject? invalidElement, out string? fieldLabel)
    {
        foreach (var element in EnabledVisualDescendants(this))
        {
            if (element is RangeInputBox { HasRangeError: true } range)
            {
                invalidElement = range;
                fieldLabel = string.IsNullOrWhiteSpace(range.Label)
                    ? Loc.T("GrpSetParameters", "Limits")
                    : range.Label;
                return true;
            }
            // 限值表用的是 RangeCell：下限 > 上限同样要拦下并定位到具体那一格，
            // 否则只能等到保存时由 ViewModel 报「某步骤」，现场不知道是 6 项里的哪一项。
            if (element is RangeCell { HasRangeError: true } cell)
            {
                invalidElement = cell;
                fieldLabel = DescribeRangeCell(cell);
                return true;
            }
            if (element is TextBox textBox
                && BindingOperations.GetBindingExpression(textBox, TextBox.TextProperty) is { } expression
                && expression.ParentBinding.ValidationRules.Count > 0)
            {
                expression.UpdateSource();
                if (Validation.GetHasError(textBox)
                    || expression.ParentBinding.ValidationRules.Any(rule =>
                        !rule.Validate(textBox.Text, System.Globalization.CultureInfo.CurrentCulture).IsValid))
                {
                    invalidElement = textBox;
                    fieldLabel = ToolTipAssistant.GetTitle(textBox);
                    return true;
                }
            }
            if (Validation.GetHasError(element))
            {
                invalidElement = element;
                fieldLabel = ToolTipAssistant.GetTitle(element);
                return true;
            }
        }

        invalidElement = null;
        fieldLabel = null;
        return false;
    }

    private static string? DescribeRangeCell(RangeCell cell)
    {
        string item = ToolTipAssistant.GetTitle(cell) ?? string.Empty;
        string step = (cell.DataContext as ModelStepRow)?.Label ?? string.Empty;
        if (string.IsNullOrWhiteSpace(item)) return string.IsNullOrWhiteSpace(step) ? null : step;
        return string.IsNullOrWhiteSpace(step) ? item : $"{step} · {item}";
    }

    private static void FocusInvalidInput(DependencyObject? invalidElement)
    {
        if (invalidElement is RangeInputBox range)
        {
            range.BringIntoView();
            range.FocusFirstInvalidBox();
            return;
        }

        if (invalidElement is RangeCell rangeCell)
        {
            rangeCell.BringIntoView();
            rangeCell.FocusFirstInvalidBox();
            return;
        }

        if (invalidElement is TextBox textBox)
        {
            textBox.BringIntoView();
            textBox.Focus();
            textBox.SelectAll();
            return;
        }

        if (invalidElement is FrameworkElement fe)
        {
            fe.BringIntoView();
            fe.Focus();
        }
    }

    private bool EnsureInputsValid()
    {
        if (EnsureInputsValidForSave(out var message)) return true;
        UiNotifier.Warning(message);
        return false;
    }

    private static IEnumerable<DependencyObject> EnabledVisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { IsEnabled: false }) continue;
            yield return child;
            foreach (var nested in EnabledVisualDescendants(child)) yield return nested;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void OnImportLegacyClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ImportLegacyAsync, Loc.T("ActImportLegacy", "Importing legacy data"));

    /// <summary>
    /// 导入失败有"哪一步没成功"的专有文案，所以内部自己接住异常；
    /// 外层 <see cref="AsyncHandler"/> 只兜底选目录之后、页面可能已失效这类意外。
    /// </summary>
    private async Task ImportLegacyAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        var dlg = new OpenFolderDialog { Title = Loc.T("MsgSelectLegacyFolder", "Select Legacy VB6 Project Folder (with .ini and .sql)") };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var res = await vm.ImportLegacyAsync(dlg.FolderName);
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgLegacyImportResult", "Models added: {0}, models overwritten by legacy data: {1}, TestRecords: {2}, INI Loaded: {3}", res.ModelsImported, res.ModelsUpdated, res.RecordsImported, res.IniImported),
                Loc.T("TitleLegacyImport", "Legacy Import"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            await ReloadAfterCommitAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(Window.GetWindow(this), Loc.F("MsgImportFailed", "Import failed: {0}", ConfigErrorText.Describe(ex)), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 保存/切换配方后必须重载运行时配置，让引擎换上新口径。
    /// 重载可能因为配方不满足 <see cref="TestConfigurationValidator"/> 而抛异常——
    /// 保存本身已经成功，这类异常不能冒到全局处理器（那里只会弹笼统的「Unexpected error」），
    /// 否则现场看不出到底是配方哪一项不合规。
    /// </summary>
    private async Task ReloadAfterCommitAsync()
    {
        if (OnModelSettingsCommittedAsync == null) return;
        try
        {
            await OnModelSettingsCommittedAsync();
        }
        catch (TestConfigurationException ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigReloadFailed",
                    "Saved, but the runtime configuration was rejected:\n{0}\n\nFix the recipe and save again.",
                    ConfigErrorText.Describe(ex)),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F("MsgConfigReloadError",
                    "Saved, but reloading the runtime configuration failed:\n{0}",
                    ConfigErrorText.Describe(ex)),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
