using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Wpf.Services;

using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Views;

/// <summary>
/// 保存前变更清单：把「这次到底改了哪几项」摊开给用户核对，
/// 尤其是正在生产的机种——确认后才落库并重载引擎。
/// 同时可复用于历史版本载入前的预览。
/// </summary>
public partial class RecipeChangeListWindow : Window
{
    public bool Confirmed { get; private set; }

    public RecipeChangeListWindow(string title, string summary, IReadOnlyList<RecipeChange> changes)
    {
        InitializeComponent();
        Title = title;
        TxtTitle.Text = title;
        TxtSummary.Text = summary;
        ChangeList.ItemsSource = changes;
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        DialogResult = true;
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnHeaderCloseClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutCatalog.TryMatch(ShortcutScope.Dialog, e, out _)) DialogResult = false;
    }
}
