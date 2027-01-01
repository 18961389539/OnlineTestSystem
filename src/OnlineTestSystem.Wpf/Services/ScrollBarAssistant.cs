using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 让 DataGrid 模板内部由 HandyControl 显式指定样式的滚动条改用应用统一的「始终可见」样式。
/// <para>
/// HandyControl 默认滚动条在未悬停时 Opacity=0，宽表（历史记录、质量分析、数据库维护等）
/// 明明还能横向滚动，鼠标和触摸屏用户却看不到滑块、也不知道右侧还有列。
/// 应用级隐式样式覆盖不到 DataGrid 模板里的显式样式，因此 DataGrid 加载后统一重设一次；
/// 需要离屏渲染的场景（截图走查）可以直接调用 <see cref="Apply"/>。
/// </para>
/// </summary>
public static class ScrollBarAssistant
{
    private static bool _registered;

    /// <summary>应用启动时调用一次：为之后加载的每个 DataGrid 自动应用可见滚动条。</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(DataGrid), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnDataGridLoaded));
    }

    private static void OnDataGridLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        Apply(grid);
        // 列显示切换、缩放改变会让滚动条重新布局；尺寸变化后再校正一次，样式引用相同时为空操作。
        grid.SizeChanged -= OnGridSizeChanged;
        grid.SizeChanged += OnGridSizeChanged;
    }

    private static void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is DataGrid grid) Apply(grid);
    }

    /// <summary>把 <paramref name="root"/> 可视树内的全部滚动条切换为统一的可见样式。</summary>
    public static void Apply(DependencyObject root)
    {
        if (Application.Current?.TryFindResource("ScrollBar.Visible") is not Style style) return;
        ApplyCore(root, style);
    }

    private static void ApplyCore(DependencyObject node, Style style)
    {
        if (node is ScrollBar bar)
        {
            if (!ReferenceEquals(bar.Style, style))
                bar.Style = style;
            // HandyControl 的控制模板会对滚动条挂淡入淡出动画：换样式后旧动画仍可能把 Opacity 压在 0，这里显式解除。
            if (bar.HasAnimatedProperties || bar.Opacity < 1)
            {
                bar.BeginAnimation(UIElement.OpacityProperty, null);
                bar.Opacity = 1;
            }
        }

        if (node is not Visual) return;
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
            ApplyCore(VisualTreeHelper.GetChild(node, i), style);
    }
}
