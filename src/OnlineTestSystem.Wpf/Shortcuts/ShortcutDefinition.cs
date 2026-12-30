using System.Windows.Input;

namespace OnlineTestSystem.Wpf.Shortcuts;

/// <summary>
/// 快捷键作用域。Global 由主窗口统一分派；其余作用域由对应页面/窗口自己查表分派，
/// 这样动作实现留在原处，手势声明却只有一份。
/// </summary>
public enum ShortcutScope
{
    Global,
    TestBench,
    ModelSettings,
    ModelStepTable,
    History,
    Quality,
    UsersAudit,
    Help,
    Dialog
}

/// <summary>
/// 一条快捷键：手势 + 所属作用域 + 速查文案键。
/// 手势与 Id 只在 <see cref="ShortcutCatalog"/> 声明一次，页面里不再出现裸的 Key 判断。
/// </summary>
public sealed record ShortcutDefinition(
    string Id,
    ShortcutScope Scope,
    ModifierKeys Modifiers,
    IReadOnlyList<Key> Keys,
    string GestureText,
    string DescriptionKey,
    bool ShowInCheatSheet = true);

/// <summary>快捷键 Id 常量：分派处按 Id 匹配动作，避免字符串散落在各页面。</summary>
public static class ShortcutIds
{
    public const string Help = "help";
    public const string CheatSheet = "cheat-sheet";
    public const string SwitchPage = "switch-page";
    public const string BarcodeConfirm = "barcode-confirm";
    public const string BarcodeClear = "barcode-clear";
    public const string StartTest = "test-start";
    public const string SaveRecipe = "recipe-save";
    public const string FocusRecipeSearch = "recipe-search";
    public const string ClearRecipeSearch = "recipe-search-clear";
    public const string StepNextRow = "step-next-row";
    public const string StepPrevRow = "step-prev-row";
    public const string StepPasteMatrix = "step-paste-matrix";
    public const string Query = "history-query";
    public const string CloseDetail = "history-close-detail";
    public const string QualityTabs = "quality-tabs";
    public const string CollapseNewUser = "users-collapse-new";
    public const string HelpSearch = "help-search";
    public const string HelpFontIncrease = "help-font-increase";
    public const string HelpFontDecrease = "help-font-decrease";
    public const string HelpFontReset = "help-font-reset";
    public const string HelpClose = "help-close";
    public const string DialogCancel = "dialog-cancel";
}
