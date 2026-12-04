using System.Windows;

namespace OnlineTestSystem.Wpf;

/// <summary>
/// UI 层资源文本查找。key 缺失时回退到英文原文，保证切换语言或资源遗漏时不会显示空串。
/// </summary>
public static class Loc
{
    public static string T(string key, string fallback)
        => Application.Current?.TryFindResource(key) as string ?? fallback;

    public static string F(string key, string fallback, params object[] args)
        => string.Format(T(key, fallback), args);
}
