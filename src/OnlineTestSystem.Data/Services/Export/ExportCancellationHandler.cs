namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 导出取消/暂停控制器。取消沿用调用方 CancellationToken；暂停为可选的协作式检查，
/// 导出循环在批次与行之间调用 <see cref="ThrowIfCancellationRequested"/> / <see cref="WaitIfPaused"/>，
/// 保证取消响应不依赖当前批次的剩余工作量。
/// </summary>
public sealed class ExportCancellationHandler : IDisposable
{
    private readonly CancellationTokenSource _cts;
    private readonly ManualResetEventSlim _resume = new(initialState: true);
    private int _paused;

    public ExportCancellationHandler(CancellationToken externalToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
    }

    public CancellationToken Token => _cts.Token;

    public bool IsPaused => Volatile.Read(ref _paused) != 0;

    public void Pause()
    {
        if (Interlocked.Exchange(ref _paused, 1) == 0)
            _resume.Reset();
    }

    public void Resume()
    {
        if (Interlocked.Exchange(ref _paused, 0) != 0)
            _resume.Set();
    }

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void ThrowIfCancellationRequested() => _cts.Token.ThrowIfCancellationRequested();

    /// <summary>暂停时阻塞等待恢复；取消会立刻打断等待并抛出取消异常。</summary>
    public void WaitIfPaused()
    {
        if (Volatile.Read(ref _paused) != 0)
        {
            try
            {
                _resume.Wait(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new OperationCanceledException(_cts.Token);
            }
        }
        _cts.Token.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        _resume.Set();
        _cts.Dispose();
        _resume.Dispose();
    }
}
