using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 触摸屏滚动支持。
/// <para>
/// 现场电脑只有触摸屏、没有鼠标：WPF 的 ScrollViewer 默认 <see cref="ScrollViewer.PanningMode"/> 为
/// <c>None</c>，手指按住页面/表格拖动不会滚动（鼠标滚轮与右侧滚动条在触摸屏上又用不了）。
/// 应用启动时注册一次类级 Loaded 处理器，凡是进入可视树的 ScrollViewer 按"允许滚动的方向"开启触摸平移：
/// 纵向页面 → VerticalOnly，宽表格（DataGrid）→ Both，下拉列表 → VerticalOnly。
/// </para>
/// <para>
/// 文本框内部的滚动宿主（PART_ContentHost）与属性面板等不启用，避免手指拖动时与光标定位/选字抢手势。
/// 鼠标滚轮、键盘与滚动条拖动不受影响。
/// </para>
/// </summary>
public static class TouchScrolling
{
    private static bool _registered;

    /// <summary>应用启动时调用一次（在创建任何窗口之前）。</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(
            typeof(ScrollViewer),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnScrollViewerLoaded));
    }

    private static void OnScrollViewerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer viewer) Apply(viewer);
    }

    /// <summary>
    /// 按滚动条可见性推导触摸平移方向。对文本输入控件模板内的 ScrollViewer 不做处理。
    /// 允许单独调用，便于页面对动态创建的滚动区复用同一口径。
    /// </summary>
    public static void Apply(ScrollViewer viewer)
    {
        if (viewer.TemplatedParent is TextBoxBase) return;

        bool horizontal = viewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled;
        bool vertical = viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;

        viewer.PanningMode = (horizontal, vertical) switch
        {
            (true, true) => PanningMode.Both,
            (true, false) => PanningMode.HorizontalOnly,
            (false, true) => PanningMode.VerticalOnly,
            _ => PanningMode.None
        };
    }
}
