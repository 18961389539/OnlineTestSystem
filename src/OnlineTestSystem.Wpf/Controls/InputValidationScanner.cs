using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 表单行内校验的公共扫描与定位。
/// <para>
/// 机种配方页与校准页都遵循同一套约定：数字输入框挂
/// <see cref="NumericValidationRule"/>，错误外观由全局
/// <c>Validation.ErrorTemplate</c>（<c>ModernErrorTemplate</c>）负责。
/// 但"红框只是提示"，真正防止脏数据落库的是<b>保存前扫一遍</b>——
/// 否则用户填了非法值、红框亮着、点保存却静默保存了旧值。
/// </para>
/// <para>
/// 按 <see cref="ValidationStep"/> 的既有用法（<c>RawProposedValue</c>），
/// 非法输入不会写回源属性，所以 ViewModel 侧的合法性检查看不到它，
/// 只有扫控件本身才发现得了。
/// </para>
/// </summary>
internal static class InputValidationScanner
{
    /// <summary>
    /// 找第一个不合法的输入控件。返回 true 时 <paramref name="element"/> 是要聚焦的控件，
    /// <paramref name="label"/> 是它在界面上的名字（取 Tooltip 标题，取不到就为 null）。
    /// </summary>
    public static bool TryFindInvalidInput(DependencyObject root, out DependencyObject? element, out string? label)
    {
        foreach (var candidate in EnabledVisualDescendants(root))
        {
            // 带校验规则的输入框：先强制回写一次，让"没失去焦点就点保存"也能被校验到。
            if (candidate is TextBox textBox
                && BindingOperations.GetBindingExpression(textBox, TextBox.TextProperty) is { } expression
                && expression.ParentBinding.ValidationRules.Count > 0)
            {
                expression.UpdateSource();
                bool invalid = Validation.GetHasError(textBox)
                               || expression.ParentBinding.ValidationRules.Any(rule =>
                                   !rule.Validate(textBox.Text, CultureInfo.CurrentCulture).IsValid);
                if (invalid)
                {
                    element = textBox;
                    label = ToolTipAssistant.GetTitle(textBox);
                    return true;
                }
            }

            if (Validation.GetHasError(candidate))
            {
                element = candidate;
                label = ToolTipAssistant.GetTitle(candidate);
                return true;
            }
        }

        element = null;
        label = null;
        return false;
    }

    /// <summary>把焦点送到出错控件，并把所在位置滚进视野。</summary>
    public static void FocusInvalidInput(DependencyObject? element)
    {
        if (element is not FrameworkElement target) return;
        target.BringIntoView();
        target.Focus();
        if (element is TextBox textBox) textBox.SelectAll();
    }

    /// <summary>只遍历启用的可见子树：被禁用（或已折叠）的输入框不参与校验。</summary>
    public static IEnumerable<DependencyObject> EnabledVisualDescendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            // 禁用或整棵折叠的子树都不参与校验：配方页表格/矩阵切换后，
            // 隐藏视图里的输入框不能抢走“首个错误”的焦点。
            if (child is UIElement { IsEnabled: false } or UIElement { Visibility: Visibility.Collapsed }) continue;
            yield return child;
            foreach (var nested in EnabledVisualDescendants(child)) yield return nested;
        }
    }
}
