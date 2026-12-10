namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 维护闸：业务写入走「共享」侧（彼此仍可并发），数据库恢复走「独占」侧。
///
/// 存在的理由：恢复流程会 <c>ClearAllPools()</c> → 删 <c>-wal/-shm</c> → <c>File.Replace</c>。
/// 这个窗口里只要有任何一个后台线程新开连接，SQLite 会立刻重建 sidecar 文件，
/// 后续删除或替换就失败，留下「库换了、日志没换」的半截状态。
/// <see cref="DatabaseWriteGate"/> 的三把业务门闩只保证同类事务互斥，拦不住这种交叉。
///
/// 实现要点：
/// • 用 TaskCompletionSource 做状态通知（SemaphoreSlim 做通知会丢唤醒，导致永久挂起）。
/// • 写者优先：独占一旦登记，新的共享请求就排队，避免持续的写入把恢复饿死。
/// • 全异步，不占用线程；UI 线程发起写入时不会因为排队而卡渲染。
/// </summary>
internal sealed class AsyncMaintenanceGate
{
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private TaskCompletionSource _changed = NewSignal();

    private int _activeShares;
    private bool _exclusiveActive;
    private bool _exclusivePending;

    private static TaskCompletionSource NewSignal()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>进入共享侧。返回的句柄必须 Dispose，否则独占侧会永久等待。</summary>
    public async Task<IDisposable> EnterSharedAsync(CancellationToken ct)
    {
        while (true)
        {
            Task? wait = null;
            await _mutex.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_exclusiveActive && !_exclusivePending)
                {
                    _activeShares++;
                    return new SharedHandle(this);
                }

                wait = _changed.Task;
            }
            finally
            {
                _mutex.Release();
            }

            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>进入独占侧：先挡住新的共享请求，再等所有在途共享退出。</summary>
    public async Task<IDisposable> EnterExclusiveAsync(CancellationToken ct)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_exclusiveActive)
                throw new InvalidOperationException("An exclusive database operation is already running.");

            _exclusivePending = true;
            Signal();
        }
        finally
        {
            _mutex.Release();
        }

        try
        {
            while (true)
            {
                Task? wait = null;
                await _mutex.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (_activeShares == 0)
                    {
                        _exclusivePending = false;
                        _exclusiveActive = true;
                        return new ExclusiveHandle(this);
                    }

                    wait = _changed.Task;
                }
                finally
                {
                    _mutex.Release();
                }

                await wait.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // 取消/异常必须撤销独占意图，否则之后所有共享请求都会在这里排队到天荒地老。
            await _mutex.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                _exclusivePending = false;
                Signal();
            }
            finally
            {
                _mutex.Release();
            }

            throw;
        }
    }

    private void ExitShared()
    {
        _mutex.Wait();
        try
        {
            if (_activeShares > 0) _activeShares--;
            if (_activeShares == 0) Signal();
        }
        finally
        {
            _mutex.Release();
        }
    }

    private void ExitExclusive()
    {
        _mutex.Wait();
        try
        {
            _exclusiveActive = false;
            Signal();
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>唤醒全部等待者重新判断条件。调用方必须已持有 <see cref="_mutex"/>。</summary>
    private void Signal()
    {
        TaskCompletionSource previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    private sealed class SharedHandle(AsyncMaintenanceGate gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            gate.ExitShared();
        }
    }

    private sealed class ExclusiveHandle(AsyncMaintenanceGate gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            gate.ExitExclusive();
        }
    }
}
