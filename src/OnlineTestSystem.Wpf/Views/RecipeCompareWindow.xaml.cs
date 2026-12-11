using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 双配方并排差异：直接复用保存前摘要的 <see cref="RecipeDiffService"/>，
/// 只列差异项，避免工程师在 70 多个参数里肉眼比对。
/// </summary>
public partial class RecipeCompareWindow : Window
{
    private readonly IReadOnlyList<VacuumModelSetting> _models;

    public RecipeCompareWindow(
        IReadOnlyList<VacuumModelSetting> models,
        string? leftName,
        string? rightName)
    {
        InitializeComponent();
        _models = models;

        LeftBox.ItemsSource = models;
        RightBox.ItemsSource = models;
        LeftBox.SelectedItem = models.FirstOrDefault(x =>
            string.Equals(x.ModelName, leftName, StringComparison.OrdinalIgnoreCase)) ?? models.FirstOrDefault();
        RightBox.SelectedItem = models.FirstOrDefault(x =>
            string.Equals(x.ModelName, rightName, StringComparison.OrdinalIgnoreCase)) ?? models.Skip(1).FirstOrDefault();

        Refresh();
    }

    private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => Refresh();

    private void Refresh()
    {
        if (LeftBox.SelectedItem is not VacuumModelSetting left
            || RightBox.SelectedItem is not VacuumModelSetting right)
            return;

        var changes = left == right
            ? Array.Empty<RecipeChange>()
            : RecipeDiffService.Compare(left, right);

        ChangeList.ItemsSource = changes;
        SummaryText.Text = changes.Count == 0
            ? Loc.T("MsgCompareNoDifference", "No differences between the selected recipes.")
            : Loc.F("MsgCompareSummary", "{0} difference(s). Left = before, right = after.", changes.Count);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _)) DialogResult = false;
    }
}
