using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// <see cref="AsyncHandler"/> 的契约：用户取消不算错误（不弹框、不上抛），
/// 正常路径必须把动作完整跑完。
/// <para>
/// 失败路径（记日志 + 弹模态框）在无头测试里会卡住，所以这里不覆盖——
/// 那条路径的价值是"别崩"，靠 <see cref="AsyncHandler.RunAsync"/> 里的 catch 兜住即可。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class AsyncHandlerTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task RunAsync_SwallowsOperationCanceled() => ui.RunAsync(async () =>
    {
        await AsyncHandler.RunAsync(
            () => throw new OperationCanceledException(),
            "cancel probe");
    });

    [Fact]
    public Task RunAsync_SwallowsTaskCanceled() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await AsyncHandler.RunAsync(() => Task.FromCanceled(cts.Token), "task cancel probe");
    });

    [Fact]
    public Task RunAsync_RunsOperationToCompletion() => ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        int calls = 0;
        await AsyncHandler.RunAsync(
            () =>
            {
                calls++;
                return Task.CompletedTask;
            },
            "ok probe");
        Assert.Equal(1, calls);
    });
}
