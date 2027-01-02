using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Controls;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.Shortcuts;
using OnlineTestSystem.Wpf.ViewModels;
using Serilog;

namespace OnlineTestSystem.Wpf.Views.Pages;

public partial class ModelSettingsPageView : UserControl
{
    public Func<Task>? OnModelSettingsCommittedAsync { get; set; }

    /// <summary>点击「实际输出」条里的「去修改」：请求主窗口跳到系统设置 · 电压设置。</summary>
    public Action? OnOpenVoltageSettingsRequested { get; set; }

    private bool _restoringSelection;
    private bool _viewPreferencesRestored;
    private ModelSettingsViewModel? _hookedVm;

    public ModelSettingsPageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookViewModel();
        Loaded += (_, _) =>
        {
            RestoreViewPreferences();
            HookViewModel();
        };
        Unloaded += (_, _) => SaveViewPreferences();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false) SaveViewPreferences();
        };
    }

    private void HookViewModel()
    {
        if (ReferenceEquals(_hookedVm, DataContext)) return;
        if (_hookedVm != null) _hookedVm.PropertyChanged -= OnVmPropertyChanged;
        _hookedVm = DataContext as ModelSettingsViewModel;
        if (_hookedVm != null) _hookedVm.PropertyChanged += OnVmPropertyChanged;
        SyncCurrentLimitValidationMaximum();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 输出限流上限随供电方式联动（交流 30 A / 直流 20 A）：输入框的行内校验规则同步收紧/放宽。
        if (e.PropertyName == nameof(ModelSettingsViewModel.CurrentLimitMaxA))
            SyncCurrentLimitValidationMaximum();

        // 切换配方后回到顶部，避免停在上一个配方的半页看不到警告与机种名。
        if (e.PropertyName == nameof(ModelSettingsViewModel.SelectedModelRow))
        {
            EditorScroll.ScrollToTop();
            UpdateActiveSectionNav();
        }
    }

    /// <summary>本机固定的配方页查看偏好：记住折叠/密度/视图等，避免每次进页面重新摆布局。</summary>
    private sealed record RecipeViewPreferences(
        bool? IsRecipeListCollapsed,
        bool? ShowStepTools,
        bool? ShowPlanPreview,
        bool? IsCaliberExpanded,
        bool? IsComfortableDensity,
        bool? IsMatrixView,
        bool? IsBasicAdvancedExpanded,
        string? RecipeSortMode,
        string? RecipeListFilter);

    private void RestoreViewPreferences()
    {
        if (_viewPreferencesRestored || DataContext is not ModelSettingsViewModel vm) return;
        _viewPreferencesRestored = true;

        try
        {
            string? json = App.LoadUiPreference("recipe.view");
            if (string.IsNullOrWhiteSpace(json))
            {
                // 这台电脑专用：首次进入把横向空间让给分步限值表，并直接用表格视图。
                vm.IsRecipeListCollapsed = true;
                vm.IsMatrixView = false;
                return;
            }

            var saved = JsonSerializer.Deserialize<RecipeViewPreferences>(json);
            if (saved == null) return;
            if (saved.IsRecipeListCollapsed is bool collapsed) vm.IsRecipeListCollapsed = collapsed;
            if (saved.ShowStepTools is bool tools) vm.ShowStepTools = tools;
            if (saved.ShowPlanPreview is bool plan) vm.ShowPlanPreview = plan;
            if (saved.IsComfortableDensity is bool density) vm.IsComfortableDensity = density;
            if (saved.IsMatrixView is bool matrix) vm.IsMatrixView = matrix;
            if (saved.IsBasicAdvancedExpanded is bool advanced) vm.IsBasicAdvancedExpanded = advanced;
            // 自定义口径配方必须始终展开该分区，不能被上次收起的偏好藏起来。
            if (saved.IsCaliberExpanded is bool caliber && (caliber || !vm.HasCustomCaliber))
                vm.IsCaliberExpanded = caliber;
            if (Enum.TryParse<RecipeSortMode>(saved.RecipeSortMode, out var sort) && Enum.IsDefined(sort))
                vm.RecipeSortMode = sort;
            if (Enum.TryParse<RecipeListFilterMode>(saved.RecipeListFilter, out var filter) && Enum.IsDefined(filter))
                vm.RecipeListFilter = filter;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Restore recipe view preferences failed");
        }
    }

    private void SaveViewPreferences()
    {
        if (!_viewPreferencesRestored || DataContext is not ModelSettingsViewModel vm) return;

        try
        {
            var prefs = new RecipeViewPreferences(
                vm.IsRecipeListCollapsed,
                vm.ShowStepTools,
                vm.ShowPlanPreview,
                vm.IsCaliberExpanded,
                vm.IsComfortableDensity,
                vm.IsMatrixView,
                vm.IsBasicAdvancedExpanded,
                vm.RecipeSortMode.ToString(),
                vm.RecipeListFilter.ToString());
            App.SaveUiPreference("recipe.view", JsonSerializer.Serialize(prefs));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Save recipe view preferences failed");
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(CopyRecipeAsync, Loc.T("ActCopyRecipe", "Copying recipe"));

    private void OnOpenHistoryClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(OpenRecipeHistoryAsync, Loc.T("ActRecipeHistory", "Loading recipe history"));

    private void OnOpenReferenceClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(OpenReferenceAsync, Loc.T("ActReferenceData", "Loading measured reference data"));

    /// <summary>点击校验摘要里的条目：直达出错字段、聚焦并闪两下；无字段落点时退回卡片级定位。</summary>
    private void OnValidationIssueClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ValidationIssue issue }) return;
        if (TryResolveFieldElement(issue) is not FrameworkElement target)
        {
            SectionHighlighter.Focus(issue.SectionKey);
            return;
        }

        target.BringIntoView();
        if (target is TextBox box)
        {
            box.Focus();
            box.SelectAll();
        }
        else
        {
            target.Focus();
        }
        SectionHighlighter.Flash(target);
    }

    /// <summary>按 ValidationIssue.Field（绑定属性名）在对应卡片或步骤行内找具体控件。</summary>
    private FrameworkElement? TryResolveFieldElement(ValidationIssue issue)
    {
        if (string.IsNullOrEmpty(issue.Field)) return null;

        DependencyObject? scope = null;
        if (!string.IsNullOrEmpty(issue.Step))
        {
            var items = issue.Field == "IsEnabled" ? StepFrozenRows : StepTable;
            for (int i = 0; i < items.Items.Count; i++)
            {
                if (items.Items[i] is ModelStepRow row && row.Step == issue.Step)
                {
                    scope = items.ItemContainerGenerator.ContainerFromIndex(i);
                    break;
                }
            }
        }
        else if (SectionHighlighter.TryGetSection(issue.SectionKey, out var card))
        {
            scope = card;
        }

        return scope is null ? null : FindBoundElement(scope, issue.Field);
    }

    private static FrameworkElement? FindBoundElement(DependencyObject root, string path)
    {
        foreach (var element in VisualDescendants(root).OfType<FrameworkElement>())
        {
            if (element is TextBox text && HasBinding(text, TextBox.TextProperty, path))
                return text;
            if (element is ComboBox combo
                && (HasBinding(combo, Selector.SelectedValueProperty, path)
                    || HasBinding(combo, Selector.SelectedIndexProperty, path)))
                return combo;
            if (element is ToggleButton toggle && HasBinding(toggle, ToggleButton.IsCheckedProperty, path))
                return toggle;
            if (element is RangeCell cell)
            {
                if (HasBinding(cell, RangeCell.LowerTextProperty, path))
                    return (FrameworkElement?)VisualDescendants(cell).OfType<TextBox>().FirstOrDefault() ?? cell;
                if (HasBinding(cell, RangeCell.UpperTextProperty, path))
                    return (FrameworkElement?)VisualDescendants(cell).OfType<TextBox>().Skip(1).FirstOrDefault() ?? cell;
            }
        }
        return null;
    }

    private static bool HasBinding(DependencyObject target, DependencyProperty property, string path)
    {
        var expression = BindingOperations.GetBindingExpression(target, property);
        return expression?.ParentBinding.Path?.Path == path;
    }

    private void OnCompareRecipesClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (vm.Models.Count < 2)
        {
            UiNotifier.Warning(Loc.T("MsgCompareNeedsTwoRecipes", "At least two recipes are required for comparison."));
            return;
        }

        var dialog = new RecipeCompareWindow(
            vm.Models.ToList(),
            vm.EditingModelName,
            vm.ActiveModelName)
        {
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.ShowDialog();
    }

    /// <summary>历史实测参考：只读最近 N 台记录，勾选后填入限值，仍由人工复核再保存。</summary>
    private async Task OpenReferenceAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;

        var report = await vm.GetModelReferenceReportAsync();
        if (report == null) return;

        var dialog = new ModelReferenceWindow(vm.ModelName, report, fills => vm.ApplyReferenceFills(fills))
        {
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (dialog.ShowDialog() == true)
            UiNotifier.Success(vm.StatusNotice);
    }

    /// <summary>
    /// 历史版本：查看不设权限；载入编辑区需要编辑权限 + 管理员解锁，
    /// 且只标脏不落库，用户确认无误后再走正常保存。
    /// </summary>
    private async Task OpenRecipeHistoryAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;

        var entries = await vm.GetRecipeHistoryAsync();
        Func<RecipeHistoryEntry, bool>? load = null;
        if (vm.CanEditModels)
        {
            load = entry =>
            {
                vm.LoadRecipeSnapshot(entry.Snapshot);
                UiNotifier.Info(vm.StatusNotice);
                return true;
            };
        }

        var dialog = new RecipeHistoryWindow(vm.EditingModelName, entries, load)
        {
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.ShowDialog();
    }

    /// <summary>数值格获得焦点即全选，省掉 Ctrl+A / 连续退格。</summary>
    private void OnStepTableGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is TextBox box) box.SelectAll();
    }

    /// <summary>
    /// 分步表键盘录入：Enter / ↓ 下一行同列，↑ 上一行同列；
    /// Ctrl+V 在剪贴板是制表符/换行分隔矩阵时按行列批量填充。
    /// 具体手势见 <see cref="ShortcutCatalog"/> 的 ModelStepTable 作用域。
    /// </summary>
    private void OnStepTablePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!ShortcutCatalog.TryMatch(ShortcutScope.ModelStepTable, e, out var shortcut)) return;

        switch (shortcut.Id)
        {
            case ShortcutIds.StepPasteMatrix:
                if (TryPasteLimitMatrix()) e.Handled = true;
                return;
            case ShortcutIds.StepNextRow:
            case ShortcutIds.StepPrevRow:
                break;
            default:
                return;
        }

        if (Keyboard.FocusedElement is not TextBox current) return;

        var (row, column) = LocateStepEditor(current);
        if (row < 0 || column < 0) return;

        int targetRow = shortcut.Id == ShortcutIds.StepPrevRow ? row - 1 : row + 1;
        if (targetRow < 0 || targetRow >= StepTable.Items.Count) return;

        var target = FindStepEditor(targetRow, column);
        if (target == null) return;

        target.Focus();
        target.SelectAll();
        e.Handled = true;
    }

    /// <summary>单值粘贴仍交给 TextBox 默认行为；只有矩阵才走批量填充。</summary>
    private bool TryPasteLimitMatrix()
    {
        if (DataContext is not ModelSettingsViewModel vm) return false;
        if (Keyboard.FocusedElement is not TextBox current) return false;
        if (!Clipboard.ContainsText()) return false;

        string text = Clipboard.GetText();
        if (!text.Contains('\t') && !text.Contains('\n') && !text.Contains('\r')) return false;

        var (row, column) = LocateStepEditor(current);
        if (row < 0 || column < 0) return false;

        var matrix = RecipeGridPasteParser.Parse(text);
        if (matrix.Count == 0) return false;

        vm.ApplyLimitMatrix(vm.StepRows[row], column, matrix);
        UiNotifier.Success(vm.StatusNotice);
        return true;
    }

    /// <summary>一行的 TextBox 视觉顺序就是表格列顺序（时长、孔径、六组上下限）。</summary>
    private (int Row, int Column) LocateStepEditor(TextBox target)
    {
        for (int row = 0; row < StepTable.Items.Count; row++)
        {
            if (StepTable.ItemContainerGenerator.ContainerFromIndex(row) is not DependencyObject container)
                continue;
            int column = VisualDescendants(container).OfType<TextBox>().ToList().IndexOf(target);
            if (column >= 0) return (row, column);
        }

        return (-1, -1);
    }

    private TextBox? FindStepEditor(int row, int column)
    {
        if (StepTable.ItemContainerGenerator.ContainerFromIndex(row) is not DependencyObject container)
            return null;
        if (StepTable.Items[row] is ModelStepRow { IsRowEditable: false })
            return null;

        var editors = VisualDescendants(container).OfType<TextBox>().ToList();
        if (editors.Count == 0) return null;

        int index = Math.Clamp(column, 0, editors.Count - 1);
        if (editors[index].IsVisible) return editors[index];
        return editors.FirstOrDefault(x => x.IsVisible);
    }

    /// <summary>横向还能滚动时显示右侧渐变阴影，提示最右侧还有列；同时同步表头水平偏移。</summary>
    private void OnStepTableScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer scroll)
        {
            StepTableScrollShadow.Visibility = scroll.ScrollableWidth > 1
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        UpdateStepHeaderPosition();
    }

    private void OnEditorScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        UpdateStepHeaderPosition();
        UpdateActiveSectionNav();
        if (DataContext is ModelSettingsViewModel vm)
            vm.ShowScrollToTop = EditorScroll.VerticalOffset > 200;
    }

    private void OnSectionNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sectionKey })
            SectionHighlighter.Focus(sectionKey);
    }

    private void OnScrollToTopClick(object sender, RoutedEventArgs e)
        => EditorScroll.ScrollToTop();

    /// <summary>按三张卡片相对视口的位置高亮分区导航当前项。</summary>
    private void UpdateActiveSectionNav()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        string active = SectionKeys.ModelBasic;
        foreach (var key in new[] { SectionKeys.ModelBasic, SectionKeys.ModelSteps, SectionKeys.ModelOutput })
        {
            if (!SectionHighlighter.TryGetSection(key, out var card) || card == null || !card.IsVisible) continue;
            if (card.TransformToVisual(EditorScroll).Transform(new Point(0, 0)).Y <= 60)
                active = key;
        }
        vm.ActiveSectionKey = active;
    }

    private void OnStepTableViewSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateStepHeaderPosition();

    /// <summary>
    /// 表头吸顶 + 横向跟随：冻结列与可滚动列的表头共用同一个纵向偏移，
    /// 可滚动列表头的内容再按 StepTableScroll.HorizontalOffset 平移。
    /// </summary>
    private void UpdateStepHeaderPosition()
    {
        if (StepTableView.ActualHeight <= 0 || StepFrozenHeader.ActualHeight <= 0) return;

        // TransformToVisual(EditorScroll) 已包含外层 VerticalOffset；
        // tableTop &lt; 0 表示表头已滚出视口上沿，需要下移贴住视口顶部。
        double tableTop = StepTableView.TransformToVisual(EditorScroll)
            .Transform(new Point(0, 0)).Y;
        double maxPin = Math.Max(0, StepTableView.ActualHeight - StepFrozenHeader.ActualHeight);
        double pinY = Math.Clamp(-tableTop, 0, maxPin);

        StepFrozenHeaderTransform.Y = pinY;
        StepScrollHeaderTransform.Y = pinY;
        StepScrollHeaderContentTransform.X = -StepTableScroll.HorizontalOffset;
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }

    private async Task CopyRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (!EnsureInputsValid()) return;

        vm.CopyForNew();
        ModelNameBox.Focus();
        ModelNameBox.SelectAll();
        UiNotifier.Info(vm.StatusNotice);
        await Task.CompletedTask;
    }

    /// <summary>新建按钮改为模板菜单：空白配方仍是其中一项，老用户的操作路径不变。</summary>
    private void OnNewRecipeMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || sender is not Button button) return;

        var menu = new ContextMenu();
        foreach (var template in vm.RecipeTemplates)
        {
            var item = new MenuItem
            {
                Header = template.Name,
                ToolTip = template.Description,
                Tag = template
            };
            item.Click += (_, _) => AsyncHandler.Run(
                () => NewRecipeFromTemplateAsync(template),
                Loc.T("ActNewBlankRecipe", "Creating recipe"));
            menu.Items.Add(item);
        }

        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private async Task NewRecipeFromTemplateAsync(RecipeTemplate template)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (!EnsureInputsValid()) return;

        vm.ApplyRecipeTemplate(template);
        ModelNameBox.Focus();
        ModelNameBox.SelectAll();
        UiNotifier.Info(vm.StatusNotice);
        await Task.CompletedTask;
    }

    /// <summary>
    /// 操作条「···」：按权限动态生成低频/维护操作。
    /// 只读用户只看到导出类动作，删除/导入等编辑动作直接不出现。
    /// </summary>
    private void OnMoreActionsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || sender is not Button button) return;

        var menu = new ContextMenu { PlacementTarget = button };

        void Add(string header, RoutedEventHandler handler)
        {
            var item = new MenuItem { Header = header };
            item.Click += handler;
            menu.Items.Add(item);
        }

        void Separator()
        {
            if (menu.Items.Count > 0 && menu.Items[^1] is not System.Windows.Controls.Separator)
                menu.Items.Add(new System.Windows.Controls.Separator());
        }

        if (vm.CanEditModels)
        {
            Add(Loc.T("BtnDelete", "Delete"), OnDeleteClick);
            Separator();
        }

        if (vm.IsEditingSavedRecipe)
            Add(Loc.T("BtnExportRecipe", "Export recipe"), OnExportRecipeClick);

        if (vm.CanEditModels)
            Add(Loc.T("BtnImportRecipe", "Import recipe"), OnImportRecipeClick);

        if (vm.IsEditingSavedRecipe)
        {
            Separator();
            Add(Loc.T("BtnExportCraftPdf", "Craft card (PDF)"), OnExportCraftPdfClick);
            Add(Loc.T("BtnExportCraftExcel", "Craft card (Excel)"), OnExportCraftExcelClick);
        }

        if (menu.Items.Count == 0) return;
        button.ContextMenu = menu;
        // 单测里页面没有宿主窗口，直接 Open 会触发 Popup 定位异常；菜单内容仍可断言。
        if (button.IsLoaded) menu.IsOpen = true;
    }

    /// <summary>步骤卡「更多 ▾」：低频入口收进菜单，一级只留预演流程 / 配方对比。</summary>
    private void OnStepMoreActionsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm || sender is not Button button) return;

        var menu = new ContextMenu { PlacementTarget = button };
        if (vm.CanViewRecipeHistory)
            AddStepMenuItem(menu, Loc.T("BtnRecipeHistory", "Recipe history"), OnOpenHistoryClick);
        if (vm.CanUseReferenceData)
            AddStepMenuItem(menu, Loc.T("BtnReferenceData", "Reference data"), OnOpenReferenceClick);
        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());

        // 说明与工具是展开/收起开关：菜单每次打开时按当前状态重算标题。
        var toolsItem = new MenuItem { Header = vm.StepToolsToggleText };
        toolsItem.Click += (_, _) => vm.ToggleStepToolsCommand.Execute(null);
        menu.Items.Add(toolsItem);

        button.ContextMenu = menu;
        // 离屏页面没有弹出层宿主，直接 Open 会触发 Popup 定位异常；菜单已挂到按钮上仍可读。
        if (button.IsLoaded) menu.IsOpen = true;
    }

    private static void AddStepMenuItem(ContextMenu menu, string header, RoutedEventHandler handler)
    {
        var item = new MenuItem { Header = header };
        item.Click += handler;
        menu.Items.Add(item);
    }

    private void OnExportRecipeClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ExportRecipeAsync, Loc.T("ActExportRecipe", "Exporting recipe"));

    private async Task ExportRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm || !vm.IsEditingSavedRecipe) return;
        var service = GetService<RecipeFileService>();
        if (service == null) return;

        var dialog = new SaveFileDialog
        {
            // 文件名不带扩展名：AddExtension 会按用户选中的筛选器补 .xlsx 或 .json，
            // 避免切到 JSON 后仍沿用 .xlsx 后缀导致内容/扩展名不一致。
            Filter = "Excel (*.xlsx)|*.xlsx|Recipe (*.json)|*.json",
            FileName = $"{SafeFileName(vm.EditingModelName)}.recipe",
            AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            await service.ExportAsync(vm.EditingModelName, dialog.FileName);
            await vm.LogRecipeArtifactExportAsync(Path.GetFileName(dialog.FileName));
            UiNotifier.Success(Loc.F(
                "MsgRecipeExported",
                "Exported recipe to {0}.",
                Path.GetFileName(dialog.FileName)));
        }
        catch (Exception ex)
        {
            UiNotifier.Warning(Loc.F("MsgRecipeExportFailed", "Export failed: {0}", ex.Message));
        }
    }

    private void OnImportRecipeClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(ImportRecipeAsync, Loc.T("ActImportRecipe", "Importing recipe"));

    private async Task ImportRecipeAsync()
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (!EnsureInputsValid()) return;

        var service = GetService<RecipeFileService>();
        if (service == null) return;

        var dialog = new OpenFileDialog
        {
            Filter = "Recipe (*.xlsx;*.json)|*.xlsx;*.json|Excel (*.xlsx)|*.xlsx|JSON (*.json)|*.json"
        };
        if (dialog.ShowDialog() != true) return;

        VacuumModelSetting recipe;
        try
        {
            recipe = await service.ReadAsync(dialog.FileName);
        }
        catch (Exception ex)
        {
            UiNotifier.Warning(Loc.F("MsgRecipeImportFailed", "Import failed: {0}", ex.Message));
            return;
        }

        bool exists = vm.Models.Any(x =>
            string.Equals(x.ModelName, recipe.ModelName, StringComparison.OrdinalIgnoreCase));
        if (exists)
        {
            var confirm = UiNotifier.ShowDialog(
                Window.GetWindow(this),
                Loc.F(
                    "MsgRecipeImportOverwrite",
                    "Recipe '{0}' already exists. Load the imported file over it? Nothing is saved until you press Save.",
                    recipe.ModelName),
                Loc.T("TitleOverwriteRecipe", "Overwrite Recipe"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
        }

        await vm.ApplyImportedRecipeAsync(recipe, exists);
        UiNotifier.Info(vm.StatusNotice);
    }

    private void OnExportCraftPdfClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(() => ExportCraftCardAsync(pdf: true),
            Loc.T("ActExportCraftCard", "Exporting craft card"));

    private void OnExportCraftExcelClick(object sender, RoutedEventArgs e)
        => AsyncHandler.Run(() => ExportCraftCardAsync(pdf: false),
            Loc.T("ActExportCraftCard", "Exporting craft card"));

    private async Task ExportCraftCardAsync(bool pdf)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        var generator = GetService<RecipeCraftCardGenerator>();
        if (generator == null) return;

        var model = vm.BuildModelFromFields();
        var dialog = new SaveFileDialog
        {
            Filter = pdf ? "PDF (*.pdf)|*.pdf" : "Excel (*.xlsx)|*.xlsx",
            FileName = $"{SafeFileName(model.ModelName)}-craft{(pdf ? ".pdf" : ".xlsx")}",
            AddExtension = true
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var texts = BuildCraftCardTexts();
            // 工艺卡上的供电方式必须与配方页显示的一致，
            // 否则现场按工艺卡接线，接线与实际测试用的那一路不符。
            await Task.Run(() =>
            {
                if (pdf) generator.GeneratePdf(model, texts, dialog.FileName, vm.GlobalTestVoltage);
                else generator.GenerateExcel(model, texts, dialog.FileName, vm.GlobalTestVoltage);
            });
            await vm.LogRecipeArtifactExportAsync(Path.GetFileName(dialog.FileName));
            UiNotifier.Success(Loc.F(
                "MsgCraftCardExported",
                "Craft card exported to {0}.",
                Path.GetFileName(dialog.FileName)));
        }
        catch (Exception ex)
        {
            UiNotifier.Warning(Loc.F("MsgCraftCardExportFailed", "Craft card export failed: {0}", ex.Message));
        }
    }

    /// <summary>点击标签小样张直接打开完整试打预览。</summary>
    private void OnLabelSampleClick(object sender, MouseButtonEventArgs e)
        => OnPreviewLabelClick(sender, e);

    /// <summary>「实际输出」条上的「去修改」：把全局试验电压入口交给主窗口导航。</summary>
    private void OnOpenVoltageSettingsClick(object sender, RoutedEventArgs e)
        => OnOpenVoltageSettingsRequested?.Invoke();

    /// <summary>
    /// 输出限流输入框的行内上限跟随供电方式（交流 30 A / 直流 20 A）。
    /// ValidationRule 不是 DependencyObject 不能直接绑定，这里按 VM 的 CurrentLimitMaxA 同步并重跑校验，
    /// 避免直流下输入 25 A 时输入框不标红、保存时才被拦。
    /// </summary>
    private void SyncCurrentLimitValidationMaximum()
    {
        if (_hookedVm == null || CurrentLimitBox == null) return;

        var rule = BindingOperations.GetBinding(CurrentLimitBox, TextBox.TextProperty)?
            .ValidationRules.OfType<NumericValidationRule>().FirstOrDefault();
        if (rule == null) return;

        double max = _hookedVm.CurrentLimitMaxA;
        if (Math.Abs(rule.Maximum - max) < 1e-9) return;

        rule.Maximum = max;
        CurrentLimitBox.GetBindingExpression(TextBox.TextProperty)?.ValidateWithoutUpdate();
    }

    /// <summary>标签试打样张：用当前配方的尺寸渲染一张合成记录，不写库。</summary>
    private void OnPreviewLabelClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;

        var printer = GetService<LabelPrintService>() ?? new LabelPrintService();
        var record = new TestRecord
        {
            RecId = "PREVIEW",
            Sn = "PREVIEW-SN",
            ModelName = string.IsNullOrWhiteSpace(vm.ModelName) ? "MODEL" : vm.ModelName,
            LineNum = vm.LineNum,
            MotorModel = vm.MotorModel,
            ProductName = vm.ProductName,
            ProductModel = vm.ProductModel,
            TestValue = "OK",
            AddTime = DateTime.Now
        };
        var options = LabelOptions.From(string.Empty, vm.LabelWidthMm, vm.LabelHeightMm);
        var document = printer.BuildDocument(record, options);

        new LabelPreviewWindow(document, printer, options)
        {
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        }.ShowDialog();
    }

    private static RecipeCraftCardTexts BuildCraftCardTexts()
    {
        var stepLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [TestSteps.Open] = Loc.T("ChkFullOpenTest", "Full Open Test"),
            [TestSteps.Eta1] = Loc.T("ChkEffTest1", "Efficiency Test 1"),
            [TestSteps.Eta2] = Loc.T("ChkEffTest2", "Efficiency Test 2"),
            [TestSteps.Eta3] = Loc.T("ChkEffTest3", "Efficiency Test 3"),
            [TestSteps.Vac] = Loc.T("ChkFullClosedVac", "Full Closed Test")
        };
        var itemLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [JudgeItemKeys.Power] = Loc.T("LblPowerCol", "Power"),
            [JudgeItemKeys.Current] = Loc.T("LblCurrentCol", "Current"),
            [JudgeItemKeys.Flow] = Loc.T("LblFlowCol", "Air flow"),
            [JudgeItemKeys.Vacuum] = Loc.T("LblVacuumCol", "Vacuum"),
            [JudgeItemKeys.InletPower] = Loc.T("LblInletPowerCol", "Inlet power"),
            [JudgeItemKeys.InletEfficiency] = Loc.T("LblInletEfficiencyCol", "Inlet efficiency")
        };

        return new RecipeCraftCardTexts(
            Loc.T("CraftCardTitle", "Recipe Craft Card"),
            Loc.T("CraftCardModel", "Model"),
            Loc.T("CraftCardLine", "Line"),
            Loc.T("LblRatedVoltage", "Rated voltage"),
            Loc.T("LblFlowUnit", "Flow unit"),
            Loc.T("CraftCardStep", "Step"),
            Loc.T("ColEnabled", "Enabled"),
            Loc.T("CraftCardTime", "Time (s)"),
            Loc.T("CraftCardHole", "Hole (mm)"),
            Loc.T("CraftCardLimits", "Judged limits"),
            Loc.T("GrpAdvancedCaliber", "Advanced caliber"),
            Loc.T("LblLabelSize", "Label size"),
            Loc.T("CraftCardExportedAt", "Exported at"),
            Loc.T("CraftCardYes", "Yes"),
            Loc.T("CraftCardNo", "No"),
            stepLabels,
            itemLabels,
            Standard: Loc.T("LblStandard", "Standard"),
            Frequency: Loc.T("LblRatedFrequency", "Rated frequency"),
            Supply: Loc.T("LblPowerSupplyType", "Power supply type"),
            VoltageTolerance: Loc.T("LblVoltageTolerance", "Voltage tolerance"),
            OrificeThickness: Loc.T("LblOrificePlateThickness", "Orifice plate thickness"));
    }

    private static string SafeFileName(string value)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value;
    }

    private static T? GetService<T>() where T : class
        => (Application.Current as App)?.Services?.GetService(typeof(T)) as T;

    /// <summary>Ctrl+S 保存、Ctrl+F 聚焦搜索、Esc 清空搜索；手势定义见 <see cref="ShortcutCatalog"/>。</summary>
    private void OnPagePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ModelSettingsViewModel vm) return;
        if (!ShortcutCatalog.TryMatch(ShortcutScope.ModelSettings, e, out var shortcut)) return;

        switch (shortcut.Id)
        {
            case ShortcutIds.SaveRecipe:
                if (vm.CanEditModels && vm.IsDirty)
                    AsyncHandler.Run(SaveRecipeAsync, Loc.T("ActSaveRecipe", "Saving recipe"));
                e.Handled = true;
                break;
            case ShortcutIds.FocusRecipeSearch:
                ModelFilterBox.Focus();
                ModelFilterBox.SelectAll();
                e.Handled = true;
                break;
            case ShortcutIds.ClearRecipeSearch:
                if (!ReferenceEquals(Keyboard.FocusedElement, ModelFilterBox) || !vm.HasModelFilter) return;
                vm.ClearModelFilterCommand.Execute(null);
                e.Handled = true;
                break;
        }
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
        if (!EnsureInputsValid()) return;
        bool allowOverwrite = vm.WillOverwriteAnotherRecipe;
        if (allowOverwrite && !ConfirmOverwriteIfNeeded(vm)) return;
        // 生产中机种保存会立刻改变主测试台判定：先把「改了哪几项」摊开核对。
        if (!ConfirmActiveModelChangesIfNeeded(vm)) return;
        if (await vm.SaveModelAsync(allowOverwrite))
        {
            UiNotifier.Success(vm.StatusNotice);
            vm.NotifySavedForActivation();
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

    /// <summary>保存成功后的一键启用：复用「选用」的权限门禁与二次确认。</summary>
    private void OnPostSaveActivateClick(object sender, RoutedEventArgs e)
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

    /// <summary>
    /// 生产中机种保存前的变更清单。非生产机种不打断；
    /// 没有任何实际变化（例如只点了保存）也不弹空窗口。
    /// </summary>
    private bool ConfirmActiveModelChangesIfNeeded(ModelSettingsViewModel vm)
    {
        if (!vm.IsEditingActiveModel) return true;

        var changes = vm.GetPendingChanges();
        if (changes.Count == 0) return true;

        var dialog = new RecipeChangeListWindow(
            Loc.T("TitleActiveRecipeSave", "Save Active Recipe"),
            Loc.F(
                "MsgActiveRecipeChangeSummary",
                "{0} change(s) will affect production immediately after saving.",
                changes.Count),
            changes)
        {
            Owner = Window.GetWindow(this),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return dialog.ShowDialog() == true;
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
        foreach (var element in InputValidationScanner.EnabledVisualDescendants(this))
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
            // 只测不判的格不参与 OK/NG，倒挂也不该阻断保存——与 ValidateModelFields 的
            // 「未判定项不设约束」保持单一真相。RangeCell 自身在 IsMuted 时也不再置 HasRangeError，
            // 这里再判一次是防御：视觉树状态可能来自旧绑定或测试直接构造。
            if (element is RangeCell { HasRangeError: true, IsMuted: false } cell)
            {
                invalidElement = cell;
                fieldLabel = DescribeRangeCell(cell);
                return true;
            }
        }

        // 限值类控件（RangeInputBox / RangeCell）有自己的范围语义，已在上面先判；
        // 剩下普通数字输入框交给共享扫描器，与校准页共用同一套判定。
        if (InputValidationScanner.TryFindInvalidInput(this, out var invalid, out var label))
        {
            invalidElement = invalid;
            fieldLabel = label;
            return true;
        }

        invalidElement = null;
        fieldLabel = null;
        return false;
    }

    private static string? DescribeRangeCell(RangeCell cell)
    {
        string item = ToolTipAssistant.GetTitle(cell) ?? string.Empty;
        // 表格视图的 DataContext 是行；指标矩阵的 DataContext 是单元格代理，步骤名要从 StepLabel 取。
        string step = cell.DataContext switch
        {
            ModelStepRow row => row.Label,
            ModelStepMatrixCell matrixCell => matrixCell.StepLabel,
            _ => string.Empty
        };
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

        if (invalidElement is TextBox)
        {
            InputValidationScanner.FocusInvalidInput(invalidElement);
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

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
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
