using System.Windows;
using HandyControl.Controls;
using HandyControl.Data;
using OnlineTestSystem.Wpf.Views;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 统一弹窗与轻提示入口：替代系统原生 MessageBox，支持浅/深色主题与非阻塞 Toast。
/// 无可视化主窗口时（如单测或启动早期）安全兜底，不抛异常。
/// </summary>
public static class UiNotifier
{
    public const string MainGrowlToken = "MainGrowl";

    public static MessageBoxResult ShowDialog(
        System.Windows.Window? owner,
        string message,
        string title,
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.Information,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        if (Application.Current == null) return defaultResult;

        var resolvedOwner = owner is { IsLoaded: true } ? owner
            : Application.Current.MainWindow is { IsLoaded: true } mw ? mw : null;

        var dlg = new ModernDialogWindow(message, title, buttons, icon, defaultResult)
        {
            Owner = resolvedOwner,
            WindowStartupLocation = resolvedOwner != null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen
        };
        dlg.ShowDialog();
        return dlg.Result;
    }

    public static void Info(string message) => ShowGrowl(() => Growl.Info(new GrowlInfo
    {
        Message = message,
        Token = MainGrowlToken,
        WaitTime = 3,
        ShowDateTime = false
    }));

    public static void Success(string message) => ShowGrowl(() => Growl.Success(new GrowlInfo
    {
        Message = message,
        Token = MainGrowlToken,
        WaitTime = 3,
        ShowDateTime = false
    }));

    public static void Warning(string message) => ShowGrowl(() => Growl.Warning(new GrowlInfo
    {
        Message = message,
        Token = MainGrowlToken,
        WaitTime = 4,
        ShowDateTime = false
    }));

    public static void Error(string message) => ShowGrowl(() => Growl.Error(new GrowlInfo
    {
        Message = message,
        Token = MainGrowlToken,
        WaitTime = 5,
        ShowDateTime = false
    }));

    private static void ShowGrowl(Action action)
    {
        try
        {
            var app = Application.Current;
            if (app?.MainWindow is not { IsLoaded: true }) return;
            if (app.Dispatcher.CheckAccess())
                action();
            else
                app.Dispatcher.BeginInvoke(action);
        }
        catch
        {
            // 测试宿主未加载 HandyControl 视觉树时忽略轻提示
        }
    }
}
