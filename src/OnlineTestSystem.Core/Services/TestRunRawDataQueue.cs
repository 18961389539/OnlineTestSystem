using System.Threading.Channels;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 原始运行数据的后台持久化队列（单消费者、FIFO）。
/// 归档写盘与样本明细入表不再占用「测量完成 → 主记录落库 → 放行」关键路径：
/// 任务在后台按入队顺序执行，调用方只在需要时通过 <see cref="DrainAsync"/> 等待。
///
/// 队列本身不是持久化设施——持久化兜底由 TestRunJournal 里的原始数据快照承担：
/// 进程在后台任务完成前崩溃，下次启动由恢复流程从 Journal 重放；
/// 队列任务失败时不会删除 Journal，同样留给下次启动重放。
/// </summary>
public sealed class TestRunRawDataQueue : IAsyncDisposable
{
    private readonly Action<string>? _log;
    private readonly Channel<WorkItem> _channel = Channel.CreateUnbounded<WorkItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pump;
    private readonly object _gate = new();
    private Task<bool> _tail = Task.FromResult(true);
    private bool _disposed;

    public TestRunRawDataQueue(Action<string>? log = null)
    {
        _log = log;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>
    /// 入队一个后台任务并立即返回；返回的任务在任务执行完成（true）或失败/取消（false）时结束。
    /// </summary>
    public Task<bool> Enqueue(Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_disposed)
            {
                completion.TrySetResult(false);
                return completion.Task;
            }
            _tail = completion.Task;
        }

        if (!_channel.Writer.TryWrite(new WorkItem(work, completion)))
        {
            lock (_gate)
            {
                if (ReferenceEquals(_tail, completion.Task)) _tail = Task.FromResult(false);
            }
            completion.TrySetResult(false);
        }
        return completion.Task;
    }

    /// <summary>等待当前已入队的全部后台任务结束（测试与停机路径使用）。</summary>
    public async Task DrainAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task<bool> tail;
            lock (_gate) tail = _tail;
            await tail.WaitAsync(ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (ReferenceEquals(tail, _tail)) return;
            }
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out var item))
                {
                    bool ok = false;
                    try
                    {
                        await item.Work(_cts.Token).ConfigureAwait(false);
                        ok = true;
                    }
                    catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                    {
                        _log?.Invoke("[RawData] Background persistence cancelled; Journal kept for recovery.");
                    }
                    catch (Exception ex)
                    {
                        _log?.Invoke($"[RawData] Background persistence failed: {ex.Message}");
                    }
                    item.Completion.TrySetResult(ok);
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // 队列正在停机：尚未处理的任务统一标记为未完成，等待方不会挂住。
        }
        finally
        {
            while (_channel.Reader.TryRead(out var left))
                left.Completion.TrySetResult(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _channel.Writer.TryComplete();
        try
        {
            await _pump.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _cts.Cancel();
            try
            {
                await _pump.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // 后台任务卡死时由进程退出兜底；Journal 仍保留未完成快照。
            }
        }
        catch (OperationCanceledException)
        {
        }
        _cts.Dispose();
    }

    private sealed record WorkItem(Func<CancellationToken, Task> Work, TaskCompletionSource<bool> Completion);
}
