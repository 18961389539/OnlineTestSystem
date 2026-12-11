using System.Collections;
using System.Collections.ObjectModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>配方列表排序方式。</summary>
public enum RecipeSortMode
{
    ActiveFirst,
    NameAsc,
    LineNum,
    RecentlyModified
}

/// <summary>配方列表快捷筛选。</summary>
public enum RecipeListFilterMode
{
    All,
    BarcodeOnly,
    CustomCaliber
}

public sealed record RecipeSortOption(RecipeSortMode Mode, string Label);

public sealed record RecipeFilterOption(RecipeListFilterMode Mode, string Label);

/// <summary>
/// ModelSettingsViewModel 的配方列表壳层（partial 拆分）：
/// 排序、计数、快捷筛选与收起/展开。
/// </summary>
public partial class ModelSettingsViewModel
{
    private ListCollectionView? _modelListView;

    public ObservableCollection<RecipeSortOption> RecipeSortOptions { get; } = new();

    public ObservableCollection<RecipeFilterOption> RecipeFilterOptions { get; } = new();

    [ObservableProperty] private RecipeSortMode _recipeSortMode = RecipeSortMode.ActiveFirst;

    partial void OnRecipeSortModeChanged(RecipeSortMode value) => ApplyRecipeSort();

    [ObservableProperty] private RecipeListFilterMode _recipeListFilter = RecipeListFilterMode.All;

    partial void OnRecipeListFilterChanged(RecipeListFilterMode value)
    {
        ModelView.Refresh();
        OnPropertyChanged(nameof(IsFilterEmpty));
        NotifyListCounts();
    }

    /// <summary>左侧列表收起后只留一条窄栏，把横向空间让给限值表。</summary>
    [ObservableProperty] private bool _isRecipeListCollapsed;

    [RelayCommand]
    private void ToggleRecipeList() => IsRecipeListCollapsed = !IsRecipeListCollapsed;

    /// <summary>当前筛选命中的配方数量，用于标题右侧计数徽标。</summary>
    public int FilteredModelCount => ModelView.Cast<object>().Count();

    public string ModelCountText => $"{FilteredModelCount} / {Models.Count}";

    private void PopulateRecipeListOptions()
    {
        RecipeSortOptions.Clear();
        RecipeSortOptions.Add(new(RecipeSortMode.ActiveFirst, Loc.T("SortActiveFirst", "Active first")));
        RecipeSortOptions.Add(new(RecipeSortMode.NameAsc, Loc.T("SortNameAsc", "Name A-Z")));
        RecipeSortOptions.Add(new(RecipeSortMode.LineNum, Loc.T("SortLineNum", "Line number")));
        RecipeSortOptions.Add(new(RecipeSortMode.RecentlyModified, Loc.T("SortRecentlyModified", "Recently modified")));

        RecipeFilterOptions.Clear();
        RecipeFilterOptions.Add(new(RecipeListFilterMode.All, Loc.T("FilterAllRecipes", "All")));
        RecipeFilterOptions.Add(new(RecipeListFilterMode.BarcodeOnly, Loc.T("FilterBarcodeOnly", "Barcode only")));
        RecipeFilterOptions.Add(new(RecipeListFilterMode.CustomCaliber, Loc.T("FilterCustomCaliber", "Custom caliber")));
    }

    /// <summary>初始化排序视图；构造函数在 ModelView 建好后调用。</summary>
    private void InitializeRecipeList()
    {
        _modelListView = (ListCollectionView)ModelView;
        ApplyRecipeSort();
        NotifyListCounts();
    }

    private void ApplyRecipeSort()
    {
        if (_modelListView == null) return;
        // SortDescriptions 做不到「生产中置顶」：目标项是动态的，只能自定义比较器。
        _modelListView.CustomSort = new RecipeModelComparer(RecipeSortMode, ActiveModelName);
    }

    private void NotifyListCounts()
    {
        OnPropertyChanged(nameof(FilteredModelCount));
        OnPropertyChanged(nameof(ModelCountText));
    }

    /// <summary>快捷筛选与文本搜索是 AND 关系：先过类别，再过关键字。</summary>
    private bool MatchesRecipeListFilter(VacuumModelSetting m)
    {
        return RecipeListFilter switch
        {
            RecipeListFilterMode.BarcodeOnly => m.UseBarcode,
            RecipeListFilterMode.CustomCaliber => IsCustomCaliberRecipe(m),
            _ => true
        };
    }

    private static bool IsCustomCaliberRecipe(VacuumModelSetting m)
        => m.LegacyDivideMaxHBy3 != CaliberDefaults.LegacyDivideMaxHBy3
           || Math.Abs(m.DcVoltageThreshold - CaliberDefaults.DcVoltageThreshold) > 1e-9
           || Math.Abs(m.DcSeriesMultiplier - CaliberDefaults.DcSeriesMultiplier) > 1e-9;

    /// <summary>生产中机种永远置顶，其余按选择的列排序，同列再按名称稳定排序。</summary>
    private sealed class RecipeModelComparer(RecipeSortMode mode, string activeName) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not VacuumModelSetting a || y is not VacuumModelSetting b) return 0;

            bool aActive = IsActive(a);
            bool bActive = IsActive(b);
            if (aActive != bActive) return aActive ? -1 : 1;

            int byMode = mode switch
            {
                RecipeSortMode.NameAsc => string.Compare(a.ModelName, b.ModelName, StringComparison.OrdinalIgnoreCase),
                RecipeSortMode.LineNum => a.LineNum != b.LineNum
                    ? a.LineNum.CompareTo(b.LineNum)
                    : string.Compare(a.ModelName, b.ModelName, StringComparison.OrdinalIgnoreCase),
                RecipeSortMode.RecentlyModified => b.AddTime != a.AddTime
                    ? b.AddTime.CompareTo(a.AddTime)
                    : string.Compare(a.ModelName, b.ModelName, StringComparison.OrdinalIgnoreCase),
                _ => 0
            };

            return byMode != 0
                ? byMode
                : string.Compare(a.ModelName, b.ModelName, StringComparison.OrdinalIgnoreCase);
        }

        private bool IsActive(VacuumModelSetting model)
            => !string.IsNullOrWhiteSpace(activeName)
               && string.Equals(model.ModelName, activeName, StringComparison.OrdinalIgnoreCase);
    }
}
