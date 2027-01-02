using System.Windows;
using System.Windows.Input;
using OnlineTestSystem.Wpf.Shortcuts;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 快捷键注册表契约：
/// ① 同一作用域内不允许重复手势（否则后注册的一项会静默吃掉前一项）；
/// ② 修饰键必须完全匹配，Ctrl+Shift+S 不能冒充 Ctrl+S；
/// ③ 速查弹窗按注册表生成，每一条对外快捷键都在里面，且文案键三语言齐全
///    （键集合一致性由 LocalizationTests 守）。
/// </summary>
[Collection(WpfCollection.Name)]
public class ShortcutCatalogTests(WpfDispatcherFixture ui)
{
    [Fact]
    public void Catalog_HasNoDuplicateGesture()
    {
        var duplicates = ShortcutCatalog.All
            .SelectMany(d => d.Keys.Select(key => (d.Scope, d.Modifiers, Key: ShortcutCatalog.Normalize(key), d.Id)))
            .GroupBy(x => (x.Scope, x.Modifiers, x.Key))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Scope}/{g.Key.Modifiers}/{g.Key.Key} → {string.Join(", ", g.Select(x => x.Id))}")
            .ToList();

        Assert.Empty(duplicates);
        Assert.NotEmpty(ShortcutCatalog.All);
    }

    [Fact]
    public void TryMatch_RequiresExactModifiers()
    {
        Assert.True(ShortcutCatalog.TryMatch(ShortcutScope.ModelSettings, Key.S, ModifierKeys.Control, out var save));
        Assert.Equal(ShortcutIds.SaveRecipe, save.Id);

        Assert.False(ShortcutCatalog.TryMatch(
            ShortcutScope.ModelSettings, Key.S, ModifierKeys.Control | ModifierKeys.Shift, out _));
        Assert.False(ShortcutCatalog.TryMatch(ShortcutScope.ModelSettings, Key.S, ModifierKeys.None, out _));
    }

    [Fact]
    public void QualityTabs_CoverAllTabs()
    {
        // 质量页有 7 个页签（总览/预警/能力/深入/专项/SPC/空气性能曲线），Ctrl+7 不能漏。
        var quality = ShortcutCatalog.All.Single(d => d.Id == ShortcutIds.QualityTabs);
        var keys = quality.Keys.Select(ShortcutCatalog.Normalize).ToList();

        Assert.Equal(7, keys.Count);
        Assert.Contains(Key.D6, keys);
        Assert.Contains(Key.D7, keys);
        Assert.True(ShortcutCatalog.TryMatch(ShortcutScope.Quality, Key.D7, ModifierKeys.Control, out var matched));
        Assert.Equal(ShortcutIds.QualityTabs, matched.Id);
        Assert.Contains("7", quality.GestureText, StringComparison.Ordinal);
    }

    [Fact]
    public void TryMatch_IsScoped()
    {
        // Ctrl+S 只在配方页生效，不应命中全局或历史页。
        Assert.False(ShortcutCatalog.TryMatch(ShortcutScope.Global, Key.S, ModifierKeys.Control, out _));
        Assert.False(ShortcutCatalog.TryMatch(ShortcutScope.History, Key.S, ModifierKeys.Control, out _));
    }

    [Theory]
    [InlineData(Key.NumPad1, Key.D1)]
    [InlineData(Key.NumPad8, Key.D8)]
    [InlineData(Key.Add, Key.OemPlus)]
    [InlineData(Key.Subtract, Key.OemMinus)]
    public void Normalize_MapsNumpadAndOperators(Key source, Key expected)
        => Assert.Equal(expected, ShortcutCatalog.Normalize(source));

    [Fact]
    public Task CheatSheet_CoversEveryVisibleShortcut() => ui.RunAsync(() =>
    {
        string body = ShortcutCatalog.BuildCheatSheetText();
        string[] lines = body.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        // 行数与「对外」条数一致：既不会漏，也不会把弹窗 Esc 这类隐含动作塞进去。
        Assert.Equal(ShortcutCatalog.All.Count(d => d.ShowInCheatSheet), lines.Length);
        foreach (var shortcut in ShortcutCatalog.All.Where(d => d.ShowInCheatSheet))
            Assert.Contains(shortcut.GestureText, body);

        return Task.CompletedTask;
    });

    [Fact]
    public Task EveryShortcut_HasLocalizedDescription() => ui.RunAsync(() =>
    {
        foreach (var shortcut in ShortcutCatalog.All)
        {
            var text = Application.Current.TryFindResource(shortcut.DescriptionKey) as string;
            Assert.False(string.IsNullOrWhiteSpace(text),
                $"{shortcut.Id} 缺少文案键 {shortcut.DescriptionKey}");
        }

        return Task.CompletedTask;
    });
}
