using System.Windows;
using System.Windows.Media;

namespace OnlineTestSystem.Wpf;

/// <summary>
/// C# 侧取色入口：优先读 Theme.xaml 的语义资源，找不到资源时用同值兜底
/// （设计器/单元测试没有 Application 实例时仍可正常工作）。
/// </summary>
public static class ThemeBrush
{
    public static Brush Get(string key, uint argbFallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) return brush;
        return new SolidColorBrush(Color.FromArgb(
            (byte)(argbFallback >> 24),
            (byte)((argbFallback >> 16) & 0xFF),
            (byte)((argbFallback >> 8) & 0xFF),
            (byte)(argbFallback & 0xFF)));
    }
}
