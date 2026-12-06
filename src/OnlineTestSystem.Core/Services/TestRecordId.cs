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
    private static long _sequence;

    public static string Create()
    {
        // 3 位 base36 可容纳 46656 个同毫秒序号，远高于现场可能产生的记录数。
        long sequence = Interlocked.Increment(ref _sequence) % 46656;
        return DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
               + ToBase36(sequence);
    }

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
