namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 单进程数据库业务门闩。SQLite 可以串行化 SQL，但“读取链尾/统计后再 SaveChanges”
/// 是多个语句构成的业务事务，必须在事务外也保证只有一个调用方执行。
/// </summary>
public static class DatabaseWriteGate
{
    private static readonly SemaphoreSlim Statistics = new(1, 1);
    private static readonly SemaphoreSlim Audit = new(1, 1);
    private static readonly SemaphoreSlim QualityAlerts = new(1, 1);

    public static Task<IDisposable> EnterStatisticsAsync(CancellationToken ct = default)
        => EnterAsync(Statistics, ct);

    public static Task<IDisposable> EnterAuditAsync(CancellationToken ct = default)
        => EnterAsync(Audit, ct);

    public static Task<IDisposable> EnterQualityAlertsAsync(CancellationToken ct = default)
        => EnterAsync(QualityAlerts, ct);

    private static async Task<IDisposable> EnterAsync(SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            gate.Release();
        }
    }

}

