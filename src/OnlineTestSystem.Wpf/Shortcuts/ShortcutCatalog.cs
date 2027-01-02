using System.Windows.Input;

namespace OnlineTestSystem.Wpf.Shortcuts;

/// <summary>
/// 全局快捷键注册表：所有手势、作用域与速查文案键都只在这里声明。
/// <para>
/// 分派方式：主窗口匹配 Global（以及质量页的 Ctrl+1~6），各页面/窗口用
/// <see cref="TryMatch(ShortcutScope, KeyEventArgs, out ShortcutDefinition)"/> 匹配自己的作用域，
/// 再按 <see cref="ShortcutIds"/> 调动作。这样既不把动作搬到一个上帝类里，也不会出现
/// 「速查写着 Ctrl+S、代码里其实是 Ctrl+D」这种漂移。
/// </para>
/// <para>重复手势在类型初始化时直接抛异常，避免后注册的一项静默覆盖前一项。</para>
/// </summary>
public static class ShortcutCatalog
{
    private static readonly Key[] DigitKeys =
    [
        Key.D1, Key.D2, Key.D3, Key.D4, Key.D5,
        Key.D6, Key.D7, Key.D8, Key.D9
    ];

    /// <summary>全部快捷键，顺序即速查弹窗的展示顺序（全局 → 主测试台 → 配方 → 历史 → 质量 → 用户 → 手册）。</summary>
    public static IReadOnlyList<ShortcutDefinition> All { get; } = CreateAll();

    /// <summary>当前按键事件是否命中指定作用域的快捷键。修饰键必须完全一致（Ctrl+Shift+S 不算 Ctrl+S）。</summary>
    public static bool TryMatch(ShortcutScope scope, KeyEventArgs e, out ShortcutDefinition definition)
        => TryMatch(scope, Normalize(e.Key), Keyboard.Modifiers, out definition);

    public static bool TryMatch(ShortcutScope scope, Key key, ModifierKeys modifiers, out ShortcutDefinition definition)
    {
        key = Normalize(key);
        foreach (var candidate in All)
        {
            if (candidate.Scope != scope || candidate.Modifiers != modifiers) continue;
            if (!candidate.Keys.Contains(key)) continue;

            definition = candidate;
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>小键盘数字与加减号归一化到主键盘键位，注册表只声明一套。</summary>
    public static Key Normalize(Key key) => key switch
    {
        Key.NumPad0 => Key.D0,
        Key.NumPad1 => Key.D1,
        Key.NumPad2 => Key.D2,
        Key.NumPad3 => Key.D3,
        Key.NumPad4 => Key.D4,
        Key.NumPad5 => Key.D5,
        Key.NumPad6 => Key.D6,
        Key.NumPad7 => Key.D7,
        Key.NumPad8 => Key.D8,
        Key.NumPad9 => Key.D9,
        Key.Add => Key.OemPlus,
        Key.Subtract => Key.OemMinus,
        _ => key
    };

    /// <summary>生成快捷键速查正文：文案来自资源，手势来自本表，两者不会各写一份。</summary>
    public static string BuildCheatSheetText()
        => string.Join(
            Environment.NewLine,
            All.Where(d => d.ShowInCheatSheet)
               .Select(d => $"· {d.GestureText}：{Loc.T(d.DescriptionKey, d.GestureText)}"));

    private static ShortcutDefinition[] CreateAll()
    {
        ShortcutDefinition[] all =
        [
            new(ShortcutIds.Help, ShortcutScope.Global, ModifierKeys.None, [Key.F1],
                "F1", "ShortcutHelp"),
            new(ShortcutIds.CheatSheet, ShortcutScope.Global, ModifierKeys.Control, [Key.OemQuestion],
                "Ctrl + /", "ShortcutCheatSheet"),
            new(ShortcutIds.SwitchPage, ShortcutScope.Global, ModifierKeys.Alt, DigitKeys,
                "Alt + 1~9", "ShortcutSwitchPage"),

            new(ShortcutIds.BarcodeConfirm, ShortcutScope.TestBench, ModifierKeys.None, [Key.Enter],
                "Enter", "ShortcutBarcodeConfirm"),
            new(ShortcutIds.BarcodeClear, ShortcutScope.TestBench, ModifierKeys.None, [Key.Escape],
                "Esc", "ShortcutBarcodeClear"),
            new(ShortcutIds.StartTest, ShortcutScope.TestBench, ModifierKeys.None, [Key.F9],
                "F9", "ShortcutStartTest"),

            new(ShortcutIds.SaveRecipe, ShortcutScope.ModelSettings, ModifierKeys.Control, [Key.S],
                "Ctrl + S", "ShortcutSaveRecipe"),
            new(ShortcutIds.FocusRecipeSearch, ShortcutScope.ModelSettings, ModifierKeys.Control, [Key.F],
                "Ctrl + F", "ShortcutFocusRecipeSearch"),
            new(ShortcutIds.ClearRecipeSearch, ShortcutScope.ModelSettings, ModifierKeys.None, [Key.Escape],
                "Esc", "ShortcutClearRecipeSearch"),

            new(ShortcutIds.SaveCalibration, ShortcutScope.Calibration, ModifierKeys.Control, [Key.S],
                "Ctrl + S", "ShortcutSaveCalibration"),

            new(ShortcutIds.StepNextRow, ShortcutScope.ModelStepTable, ModifierKeys.None, [Key.Enter, Key.Down],
                "Enter / ↓", "ShortcutStepNextRow"),
            new(ShortcutIds.StepPrevRow, ShortcutScope.ModelStepTable, ModifierKeys.None, [Key.Up],
                "↑", "ShortcutStepPrevRow"),
            new(ShortcutIds.StepPasteMatrix, ShortcutScope.ModelStepTable, ModifierKeys.Control, [Key.V],
                "Ctrl + V", "ShortcutStepPasteMatrix"),

            new(ShortcutIds.Query, ShortcutScope.History, ModifierKeys.None, [Key.Enter],
                "Enter", "ShortcutQuery"),
            new(ShortcutIds.CloseDetail, ShortcutScope.History, ModifierKeys.None, [Key.Escape],
                "Esc", "ShortcutCloseDetail"),

            new(ShortcutIds.QualityTabs, ShortcutScope.Quality, ModifierKeys.Control,
                [Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7],
                "Ctrl + 1~7", "ShortcutQualityTabs"),

            new(ShortcutIds.HelpSearch, ShortcutScope.Help, ModifierKeys.Control, [Key.F],
                "Ctrl + F", "ShortcutHelpSearch"),
            new(ShortcutIds.HelpFontIncrease, ShortcutScope.Help, ModifierKeys.Control, [Key.OemPlus],
                "Ctrl + +", "ShortcutHelpFontIncrease"),
            // 主键盘的「+」是 Shift+=，保留 Ctrl+Shift+加号也能放大（与旧行为一致）。
            new(ShortcutIds.HelpFontIncrease, ShortcutScope.Help, ModifierKeys.Control | ModifierKeys.Shift, [Key.OemPlus],
                "Ctrl + +", "ShortcutHelpFontIncrease", ShowInCheatSheet: false),
            new(ShortcutIds.HelpFontDecrease, ShortcutScope.Help, ModifierKeys.Control, [Key.OemMinus],
                "Ctrl + -", "ShortcutHelpFontDecrease"),
            new(ShortcutIds.HelpFontReset, ShortcutScope.Help, ModifierKeys.Control, [Key.D0],
                "Ctrl + 0", "ShortcutHelpFontReset"),
            new(ShortcutIds.HelpClose, ShortcutScope.Help, ModifierKeys.None, [Key.Escape],
                "Esc", "ShortcutHelpClose"),

            // 弹窗 Esc 是隐含动作，不占速查篇幅。
            new(ShortcutIds.DialogCancel, ShortcutScope.Dialog, ModifierKeys.None, [Key.Escape],
                "Esc", "ShortcutDialogCancel", ShowInCheatSheet: false)
        ];

        var conflicts = all
            .SelectMany(d => d.Keys.Select(key => (d.Scope, d.Modifiers, Key: key, d.Id)))
            .GroupBy(x => (x.Scope, x.Modifiers, x.Key))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Scope}/{g.Key.Modifiers}/{g.Key.Key} → {string.Join(", ", g.Select(x => x.Id))}")
            .ToArray();
        if (conflicts.Length > 0)
            throw new InvalidOperationException("快捷键冲突：" + string.Join("；", conflicts));

        return all;
    }
}
