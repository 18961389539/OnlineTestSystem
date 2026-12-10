using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// RecId 是主键且不允许「冲突就改号」（补存重放靠它做幂等），唯一性必须成立。
/// </summary>
public class TestRecordIdTests
{
    [Fact]
    public void Create_ProducesTwentyCharId()
    {
        string id = TestRecordId.Create();

        Assert.Equal(20, id.Length);
        Assert.Matches("^[0-9]{17}[0-9A-Z]{3}$", id);
    }

    [Fact]
    public void Create_IsUniqueUnderConcurrency()
    {
        const int count = 20_000;
        var ids = new System.Collections.Concurrent.ConcurrentBag<string>();

        Parallel.For(0, count, _ => ids.Add(TestRecordId.Create()));

        Assert.Equal(count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// 时间戳部分必须单调不减：NTP 回拨后若时间戳退回去，同一毫秒可能二次出现。
    /// 这里连续取值，只验证同一批次内不倒退（系统时钟在这段时间内不会跳变）。
    /// </summary>
    [Fact]
    public void Create_TimestampIsMonotonic()
    {
        string previous = TestRecordId.Create();

        for (int i = 0; i < 2_000; i++)
        {
            string current = TestRecordId.Create();
            Assert.True(
                string.CompareOrdinal(current[..17], previous[..17]) >= 0,
                $"时间戳倒退：{previous} -> {current}");
            previous = current;
        }
    }
}
