using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 配方变更记录。只展示审计快照，不直接改库；
/// 「载入到编辑区」由页面注入回调，先过管理员门禁，再标脏供人工复核。
/// </summary>
public partial class RecipeHistoryWindow : Window
{
    private readonly Func<RecipeHistoryEntry, bool>? _load;

    public RecipeHistoryWindow(
        string modelName,
        IReadOnlyList<RecipeHistoryEntry> entries,
        Func<RecipeHistoryEntry, bool>? load)
    {
        InitializeComponent();
        _load = load;

        Title = Loc.F("TitleRecipeHistory", "Change history - {0}", modelName);
        TxtTitle.Text = Title;
        HistoryList.ItemsSource = entries;

        bool empty = entries.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        BtnLoad.IsEnabled = !empty && load != null;
        if (!empty) HistoryList.SelectedIndex = 0;
    }

    private void OnLoadClick(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not RecipeHistoryEntry entry) return;
        if (_load?.Invoke(entry) != true) return;
        DialogResult = true;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _)) DialogResult = false;
    }
}
