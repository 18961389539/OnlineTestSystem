using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Tests;

public class DeviceFreshnessTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Disconnected_IsUnknown()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(false, true, Now, Now);
        Assert.Equal(DeviceDataFreshness.Unknown, freshness);
    }

    [Fact]
    public void ConnectedButNotTesting_IsIdle()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(true, false, null, Now);
        Assert.Equal(DeviceDataFreshness.Idle, freshness);
    }

    [Fact]
    public void TestingWithoutAnyFrame_IsWarning()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(true, true, null, Now);
        Assert.Equal(DeviceDataFreshness.Warning, freshness);
    }

    [Fact]
    public void TestingWithRecentFrame_IsFresh()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(true, true, Now.AddSeconds(-5), Now);
        Assert.Equal(DeviceDataFreshness.Fresh, freshness);
    }

    [Fact]
    public void TestingWithDelayedFrame_IsWarning()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(true, true, Now.AddSeconds(-20), Now);
        Assert.Equal(DeviceDataFreshness.Warning, freshness);
    }

    [Fact]
    public void TestingWithStaleFrame_IsStale()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(true, true, Now.AddSeconds(-40), Now);
        Assert.Equal(DeviceDataFreshness.Stale, freshness);
    }

    [Fact]
    public void FutureFrame_IsTreatedAsFresh()
    {
        var freshness = DeviceFreshnessEvaluator.Evaluate(true, true, Now.AddSeconds(3), Now);
        Assert.Equal(DeviceDataFreshness.Fresh, freshness);
    }
}