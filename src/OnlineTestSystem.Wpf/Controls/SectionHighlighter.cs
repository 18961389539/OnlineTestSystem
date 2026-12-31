using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OnlineTestSystem.Wpf.Controls;

/// <summary>
/// 页面需要先做前置动作（例如切换系统设置的类别）才能让目标分区可见时实现此接口。
/// 高亮前由宿主窗口调用一次，返回 false 表示该页面不认识这个分区键。
/// </summary>
public interface ISectionFocusHost
{
    bool PrepareSection(string sectionKey);
}

/// <summary>
/// 分区定位与高亮。
/// <para>
/// 用法：在<b>分区容器</b>上挂 <c>controls:SectionHighlighter.Key="Model.Basic"</c>，
/// 然后在需要"把用户送到出错的设置项"时调用 <see cref="Focus"/>：滚动到可见 + 双闪 2 秒。
/// </para>
/// <para>
/// 不用"按控件名 FindName"的原因：限值格子在 <c>ItemsControl</c> 的数据模板里，
/// 同名字会重复出现多份，FindName 拿到的未必是用户正在看的那一份；分区容器只有一份。
/// </para>
/// <para>
/// 高亮走 <see cref="Adorner"/> 而不是改 <c>Background</c>：主题画刷是 <c>DynamicResource</c>
/// 且多为冻结对象，直接对 <c>Background.Color</c> 做动画会抛"已冻结"异常，且动画结束后
/// 还原不到样式里的原值。Adorner 叠在最上层，不碰元素自身任何属性。
/// </para>
/// </summary>
public static class SectionHighlighter
{
    /// <summary>分区键，取值见 <see cref="Services.SectionKeys"/>。</summary>
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(SectionHighlighter), new PropertyMetadata(null, OnKeyChanged));

    public static string? GetKey(DependencyObject obj) => (string?)obj.GetValue(KeyProperty);

    public static void SetKey(DependencyObject obj, string? value) => obj.SetValue(KeyProperty, value);

    private static readonly Dictionary<string, WeakReference<FrameworkElement>> Registry =
        new(StringComparer.Ordinal);

    private static readonly TimeSpan FlashDuration = TimeSpan.FromMilliseconds(2000);

    /// <summary>
    /// 把用户送到指定分区：滚动到可见并双闪。返回 false 表示该分区当前不存在或不可见
    /// （例如页面还没加载、或分区被折叠），调用方不必再做什么。
    /// </summary>
    public static bool Focus(string? sectionKey)
    {
        if (!TryGetSection(sectionKey, out var element) || element == null) return false;

        // 分区被折叠 / 页面还没显示时不要高亮：闪一个用户看不见的框比不闪更让人困惑。
        if (!element.IsVisible) return false;

        element.BringIntoView();
        Flash(element);
        return true;
    }

    /// <summary>取得已注册的分区容器，供调用方在分区内部进一步定位具体字段。</summary>
    public static bool TryGetSection(string? sectionKey, out FrameworkElement? element)
    {
        element = null;
        if (string.IsNullOrWhiteSpace(sectionKey)) return false;
        if (!Registry.TryGetValue(sectionKey, out var weak) || !weak.TryGetTarget(out var found)) return false;
        element = found;
        return true;
    }

    /// <summary>
    /// 清空注册表。仅供测试在用例之间重置状态：正常运行时元素 Unloaded 会自动注销，
    /// 不需要调用这里（WPF 测试共用同一个 Dispatcher，残留键会跨用例串味）。
    /// </summary>
    public static void ResetForTests() => Registry.Clear();

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        if (e.OldValue is string oldKey && Registry.TryGetValue(oldKey, out var oldWeak)
            && oldWeak.TryGetTarget(out var oldTarget) && ReferenceEquals(oldTarget, element))
        {
            Registry.Remove(oldKey);
        }

        if (e.NewValue is not string key || string.IsNullOrWhiteSpace(key)) return;

        Registry[key] = new WeakReference<FrameworkElement>(element);

        // 页面被销毁后弱引用会失效，但键会一直占位；Unloaded 时主动注销，避免
        // "注册表里还是上一份页面实例"导致后续 Focus 永远打空。
        element.Unloaded -= OnElementUnloaded;
        element.Unloaded += OnElementUnloaded;
    }

    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;

        string? key = GetKey(element);
        if (key is null) return;
        if (Registry.TryGetValue(key, out var weak) && weak.TryGetTarget(out var target)
            && ReferenceEquals(target, element))
        {
            Registry.Remove(key);
        }
    }

    /// <summary>对任意元素（分区或具体字段控件）闪两下描边并淡出。</summary>
    public static void Flash(FrameworkElement element)
    {
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer is null) return;

        var brush = element.TryFindResource("Brush.Warning") as Brush ?? Brushes.OrangeRed;
        var adorner = new FlashAdorner(element, brush);
        layer.Add(adorner);

        var animation = new DoubleAnimationUsingKeyFrames { Duration = FlashDuration };
        // 两下快闪再淡出：单次长亮容易被当成"页面装饰"，闪两次才读得出"看这里"。
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(560))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(960))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1400))));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(FlashDuration)));

        animation.Completed += (_, _) =>
        {
            // 元素在动画期间被卸载时 layer 可能已经不含这个 adorner，Remove 前先确认。
            if (layer.GetAdorners(element)?.Contains(adorner) == true) layer.Remove(adorner);
        };

        adorner.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    /// <summary>只负责画一圈会呼吸的描边，不参与命中测试。</summary>
    private sealed class FlashAdorner : Adorner
    {
        private readonly Pen _pen;

        public FlashAdorner(UIElement adornedElement, Brush brush) : base(adornedElement)
        {
            IsHitTestVisible = false;
            _pen = new Pen(brush, 2.4) { LineJoin = PenLineJoin.Round };
            _pen.Freeze();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            double half = _pen.Thickness / 2;
            double width = Math.Max(0, ActualWidth - _pen.Thickness);
            double height = Math.Max(0, ActualHeight - _pen.Thickness);
            // 内缩半个笔宽，否则描边会被容器边界裁掉一半。
            drawingContext.DrawRoundedRectangle(
                null, _pen, new Rect(new Point(half, half), new Size(width, height)), 6, 6);
        }
    }
}
