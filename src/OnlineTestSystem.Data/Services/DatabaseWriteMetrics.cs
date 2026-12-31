using System.Collections.Concurrent;
using System.Diagnostics;

namespace OnlineTestSystem.Data.Services;

/// <summary>某一类数据库写入操作的等待/持锁耗时快照（P50/P95，单位毫秒）。</summary>
public sealed record DatabaseWriteMetricSnapshot(
    string Operation,
    DatabaseWritePriority Priority,
    int SampleCount,
    double WaitP50Ms,
    double WaitP95Ms,
    double HoldP50Ms,
    double HoldP95Ms)
{
    public double TotalP95Ms => WaitP95Ms + HoldP95Ms;
}

/// <summary>
/// 写入调度指标：按操作名记录进入队列到获得写锁的等待耗时（Wait）与持锁执行耗时（Hold）。
/// <para>
/// 每类操作只保留最近 <see cref="Capacity"/> 个样本（环形缓冲），避免长期运行无限增长。
/// 指标采集本身无锁（每操作一个轻量锁），不计入写入事务耗时。
/// </para>
/// </summary>
public static class DatabaseWriteMetrics
{
    private const int Capacity = 512;

    private static readonly ConcurrentDictionary<string, OperationRecorder> Recorders =
        new(StringComparer.Ordinal);

    private static long _deferredLowPriorityStarts;

    /// <summary>因更高优先级任务插队而被延后启动的次数。</summary>
    public static long DeferredLowPriorityStarts => Interlocked.Read(ref _deferredLowPriorityStarts);

    /// <summary>记录一次写入的等待与持锁耗时。</summary>
    public static void Record(
        string operation,
        DatabaseWritePriority priority,
        TimeSpan wait,
        TimeSpan hold)
    {
        if (string.IsNullOrEmpty(operation)) return;
        OperationRecorder recorder = Recorders.GetOrAdd(operation, static name => new OperationRecorder(name));
        recorder.Record(priority, wait.TotalMilliseconds, hold.TotalMilliseconds);
    }

    /// <summary>记录一次「高优先级插队、低优先级暂缓启动」。</summary>
    public static void RecordDeferredLowPriorityStart()
        => Interlocked.Increment(ref _deferredLowPriorityStarts);

    /// <summary>获取所有操作的指标快照，按操作名排序。</summary>
    public static IReadOnlyList<DatabaseWriteMetricSnapshot> GetSnapshots()
        => Recorders.Values
            .OrderBy(x => x.Operation, StringComparer.Ordinal)
            .Select(x => x.Snapshot())
            .ToList();

    /// <summary>按操作名取快照；没有样本时返回 null。</summary>
    public static DatabaseWriteMetricSnapshot? GetSnapshot(string operation)
        => Recorders.TryGetValue(operation, out OperationRecorder? recorder)
            ? recorder.Snapshot()
            : null;

    /// <summary>清理所有指标（测试与诊断重置使用）。</summary>
    public static void Reset()
    {
        Recorders.Clear();
        Interlocked.Exchange(ref _deferredLowPriorityStarts, 0);
    }

    private sealed class OperationRecorder
    {
        private readonly object _sync = new();
        private readonly double[] _waits = new double[Capacity];
        private readonly double[] _holds = new double[Capacity];
        private int _next;
        private int _count;
        private DatabaseWritePriority _priority;

        public OperationRecorder(string operation) => Operation = operation;

        public string Operation { get; }

        public void Record(DatabaseWritePriority priority, double waitMs, double holdMs)
        {
            lock (_sync)
            {
                _priority = priority;
                _waits[_next] = waitMs;
                _holds[_next] = holdMs;
                _next = (_next + 1) % Capacity;
                if (_count < Capacity) _count++;
            }
        }

        public DatabaseWriteMetricSnapshot Snapshot()
        {
            double[] waits;
            double[] holds;
            int count;
            DatabaseWritePriority priority;
            lock (_sync)
            {
                count = _count;
                priority = _priority;
                waits = new double[count];
                holds = new double[count];
                if (count == 0) return new DatabaseWriteMetricSnapshot(Operation, priority, 0, 0, 0, 0, 0);
                if (count < Capacity)
                {
                    Array.Copy(_waits, waits, count);
                    Array.Copy(_holds, holds, count);
                }
                else
                {
                    // 环形缓冲已绕回：按时间顺序复制（从 _next 开始）。
                    int tail = _count - _next;
                    Array.Copy(_waits, _next, waits, 0, tail);
                    Array.Copy(_waits, 0, waits, tail, _next);
                    Array.Copy(_holds, _next, holds, 0, tail);
                    Array.Copy(_holds, 0, holds, tail, _next);
                }
            }
            Array.Sort(waits);
            Array.Sort(holds);
            return new DatabaseWriteMetricSnapshot(
                Operation,
                priority,
                count,
                Percentile(waits, 50),
                Percentile(waits, 95),
                Percentile(holds, 50),
                Percentile(holds, 95));
        }

        private static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0) return 0;
            int index = (int)Math.Ceiling(sorted.Length * percentile / 100.0) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }
    }
}
