namespace OnlineTestSystem.Hardware.Serial;

/// <summary>
/// 串口接收缓冲：由 <c>SerialPort.DataReceived</c> 在后台把收到的字节追加进来，
/// 读取方用「等到字节数够了 / 等到换行 / 到截止时间」异步等待，不再用 <c>Task.Delay</c> 轮询 <c>BytesToRead</c>。
///
/// 并发约束：调用方（<see cref="SerialPortChannel"/>）用信号量串行化「一次只发一帧、等一帧」，
/// 因此同一时刻至多一个等待方；追加与等待之间的状态由内部锁保护，等待在锁外挂起。
/// </summary>
public sealed class SerialReceiveBuffer
{
    private readonly object _gate = new();
    private byte[] _data = new byte[256];
    private int _count;
    private TaskCompletionSource? _waiter;

    /// <summary>当前已缓冲但尚未取走的字节数。</summary>
    public int Count
    {
        get { lock (_gate) return _count; }
    }

    /// <summary>追加收到的字节；若有等待方，唤醒它重新判断条件。</summary>
    public void Append(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty) return;

        lock (_gate)
        {
            if (_count + chunk.Length > _data.Length)
            {
                int capacity = _data.Length;
                while (capacity < _count + chunk.Length) capacity *= 2;
                Array.Resize(ref _data, capacity);
            }
            chunk.CopyTo(_data.AsSpan(_count));
            _count += chunk.Length;

            // 先摘掉等待方再完成：已完成的 TCS 不能留给下一轮等待，否则下一次等待会被立刻放行造成空转。
            var waiter = _waiter;
            _waiter = null;
            waiter?.TrySetResult();
        }
    }

    /// <summary>取走全部已缓冲字节并清空。</summary>
    public byte[] TakeAll() => TakeUpTo(int.MaxValue);

    /// <summary>取走前 <paramref name="maxBytes"/> 字节（不足则取全部），剩余一并丢弃——与「每次请求前清缓冲」的旧行为一致。</summary>
    public byte[] TakeUpTo(int maxBytes)
    {
        lock (_gate)
        {
            int take = Math.Clamp(maxBytes, 0, _count);
            byte[] result = take == 0 ? Array.Empty<byte>() : _data.AsSpan(0, take).ToArray();
            _count = 0;
            return result;
        }
    }

    /// <summary>只看不取：返回前 <paramref name="maxBytes"/> 字节的副本。</summary>
    public byte[] Peek(int maxBytes)
    {
        lock (_gate)
        {
            int take = Math.Clamp(maxBytes, 0, _count);
            return take == 0 ? Array.Empty<byte>() : _data.AsSpan(0, take).ToArray();
        }
    }

    /// <summary>缓冲里是否已有换行符（ASCII 0x0A）。</summary>
    public bool ContainsNewLine()
    {
        lock (_gate) return _data.AsSpan(0, _count).IndexOf((byte)'\n') >= 0;
    }

    /// <summary>丢弃尚未取走的字节（每次发新请求前调用）。</summary>
    public void Clear()
    {
        lock (_gate) _count = 0;
    }

    /// <summary>等缓冲里至少有 <paramref name="count"/> 字节。返回 false 表示到截止时间仍不够。</summary>
    public Task<bool> WaitForCountAsync(int count, long deadlineMs, CancellationToken ct)
        => WaitAsyncLocked(() => _count >= Math.Max(0, count), deadlineMs, ct);

    /// <summary>等到缓冲里出现换行符（ASCII 0x0A）。返回 false 表示到截止时间仍没有。</summary>
    public Task<bool> WaitForNewLineAsync(long deadlineMs, CancellationToken ct)
        => WaitAsyncLocked(() => _data.AsSpan(0, _count).IndexOf((byte)'\n') >= 0, deadlineMs, ct);

    /// <param name="ready">在持有内部锁的前提下判断条件是否已满足（不得再自行加锁或做耗时操作）。</param>
    /// <param name="deadlineMs">截止时间，<see cref="Environment.TickCount64"/> 基准的毫秒值。</param>
    private async Task<bool> WaitAsyncLocked(Func<bool> ready, long deadlineMs, CancellationToken ct)
    {
        while (true)
        {
            Task waiter;
            lock (_gate)
            {
                if (ready()) return true;
                if (deadlineMs - Environment.TickCount64 <= 0) return false;
                _waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waiter = _waiter.Task;
            }

            try
            {
                int remainingMs = (int)Math.Max(1, deadlineMs - Environment.TickCount64);
                await waiter.WaitAsync(TimeSpan.FromMilliseconds(remainingMs), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 回到循环顶部在锁内复核一次：数据可能恰好在超时边界到达，不能只看超时结果。
            }
        }
    }
}
