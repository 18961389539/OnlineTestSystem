using System.Globalization;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试记录唯一标识：17 位毫秒时间戳 + 3 位进程内序号，共 20 位，
/// 与 testrecord.RecId 的 20 字符主键长度一致。
/// 补存重放依赖这个标识做幂等判断，不能再像以前那样在遇到主键冲突时改号。
/// </summary>
public static class TestRecordId
{
    private const string Base36 = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    /// <summary>上一次生成的毫秒时间戳（本地时间基准）。用来把时钟回拨"钳"成单调递增。</summary>
    private static long _lastMilliseconds;

    private static long _sequence;

    public static string Create()
    {
        // 3 位 base36 可容纳 46656 个同毫秒序号，远高于现场可能产生的记录数。
        long sequence = Interlocked.Increment(ref _sequence) % 46656;
        return ToTimestamp(NextMonotonicMilliseconds())
               + ToBase36(sequence);
    }

    /// <summary>
    /// 取一个严格递增的毫秒时间戳。
    ///
    /// 直接用 DateTime.Now 的隐患：NTP 校时或夏令时回拨会让同一毫秒再次出现，
    /// 而 RecId 是主键、且规则上不允许「冲突就改号」（补存重放靠它做幂等），
    /// 一旦撞上就是永久性写入失败。
    /// 这里取 max(当前时钟, 上次 + 1ms)：正常走时与系统时钟一致，回拨时自动顺延，
    /// 最坏情况是时间戳略微超前，但唯一性有保证。
    /// </summary>
    private static long NextMonotonicMilliseconds()
    {
        long candidate = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;

        while (true)
        {
            long previous = Interlocked.Read(ref _lastMilliseconds);
            long next = candidate > previous ? candidate : previous + 1;
            if (Interlocked.CompareExchange(ref _lastMilliseconds, next, previous) == previous)
                return next;
        }
    }

    private static string ToTimestamp(long milliseconds)
        => new DateTime(milliseconds * TimeSpan.TicksPerMillisecond)
            .ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);

    private static string ToBase36(long value)
    {
        Span<char> chars = stackalloc char[3];
        for (int i = 2; i >= 0; i--)
        {
            chars[i] = Base36[(int)(value % 36)];
            value /= 36;
        }
        return new string(chars);
    }
}
