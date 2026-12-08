using Serilog;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// <c>async void</c> 事件处理器的统一兜底。
/// <para>
/// 事件处理器必须是 <c>async void</c>，一旦异常逃出去，只能落到
/// <c>App.DispatcherUnhandledException</c> 的全局兜底：日志只有一行
/// "Unhandled UI exception"，界面弹的是没有上下文的通用文案，操作员既不知道
/// 是哪个动作失败、也不知道数据有没有落库。
/// </para>
/// <para>
/// 所以处理器一律写成「同步入口 → <see cref="Run"/>」：异常在这里就地捕获，
/// 日志带上操作名，提示走 <see cref="ConfigErrorText"/> 的本地化口径。
/// </para>
/// </summary>
public static class AsyncHandler
{
    /// <summary>
    /// 事件处理器的唯一入口：必须由<b>同步</b>方法调用，例如
    /// <c>private void OnSaveClick(...) =&gt; AsyncHandler.Run(SaveAsync, Loc.T("ActSaveRecipe", "Saving recipe"));</c>
    /// </summary>
    /// <param name="operation">实际要跑的动作。</param>
    /// <param name="operationName">已经本地化的动作名（用于提示与日志）。</param>
    public static async void Run(Func<Task> operation, string operationName)
        => await RunAsync(operation, operationName);

    /// <summary>
    /// <see cref="Run"/> 的可等待版本。分离出来是为了让"吞掉取消、上报失败"这段逻辑
    /// 能被测试直接验证——<c>async void</c> 本身无法被等待，也捕获不到断言失败。
    /// 业务代码不要用它来代替正常的事件处理器写法：失败时会弹模态框，不适合放进事务或后台流程。
    /// </summary>
    public static async Task RunAsync(Func<Task> operation, string operationName)
    {
        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            // 用户主动取消（关窗、切页、点取消）不算错误，也不该弹框。
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Unhandled error in UI action {Operation}", operationName);
            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgOperationFailed", "{0} failed: {1}", operationName, ConfigErrorText.Describe(ex)),
                Loc.T("TitleError", "Error"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }
    }
}
