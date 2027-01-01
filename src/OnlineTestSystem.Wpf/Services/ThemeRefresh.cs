using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 主题切换后需要主动重新取色或重绘的控件 / 视图模型。
/// 绝大多数界面通过 <c>DynamicResource</c> 自动刷新，只有 C# 取色、转换器结果和自绘内容需要这个入口。
/// </summary>
public interface IThemeAware
{
    void OnThemeChanged();
}

/// <summary>
/// 主题资源字典替换后的统一刷新：
/// <list type="bullet">
/// <item>调用实现了 <see cref="IThemeAware"/> 的控件与视图模型（代码里缓存了主题画刷）；</item>
/// <item>重新求值本地绑定（转换器返回主题画刷的绑定不会因资源字典替换自动重跑）。</item>
/// </list>
/// </summary>
internal static class ThemeRefresh
{
    public static void RefreshAllWindows()
    {
        var app = Application.Current;
        if (app == null) return;

        foreach (Window window in app.Windows)
            RefreshTree(window);
    }

    public static void RefreshTree(DependencyObject root)
    {
        var visited = new HashSet<DependencyObject>();
        var refreshedViewModels = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Walk(root, visited, refreshedViewModels);
    }

    private static void Walk(DependencyObject node, HashSet<DependencyObject> visited, HashSet<object> refreshedViewModels)
    {
        if (!visited.Add(node)) return;

        if (node is IThemeAware aware)
            aware.OnThemeChanged();

        if (node is FrameworkElement { DataContext: IThemeAware viewModel } && refreshedViewModels.Add(viewModel))
            viewModel.OnThemeChanged();

        // 只重算目标是画刷/颜色的本地绑定：这类转换器结果不会随资源字典替换自动重跑。
        // 不碰文本/集合绑定，避免把正在编辑但尚未提交的输入用旧源值覆盖。
        var values = node.GetLocalValueEnumerator();
        while (values.MoveNext())
        {
            var property = values.Current.Property;
            if (property.PropertyType != typeof(Brush) && property.PropertyType != typeof(Color)) continue;

            var expression = BindingOperations.GetBindingExpressionBase(node, property);
            if (expression == null) continue;
            try
            {
                expression.UpdateTarget();
            }
            catch
            {
                // 单个绑定刷新失败不应中断整窗换肤；它会在源属性下次变更时自然重算。
            }
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
            Walk(VisualTreeHelper.GetChild(node, i), visited, refreshedViewModels);
    }
}
