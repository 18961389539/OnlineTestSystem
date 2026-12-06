using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class QualityInsightsViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task FilterChangeDuringLoad_ReloadsLatestQuery()
        => ui.RunAsync(async () =>
        {
            var service = new BlockingInsightService();
            var vm = new QualityInsightsViewModel(service);

            var firstQuery = new QualityQuery(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 2), null, null, QualityGroupBy.Day);
            var secondQuery = new QualityQuery(
                new DateTime(2026, 11, 1), new DateTime(2026, 11, 2), "M2", null, QualityGroupBy.Day);

            vm.Invalidate(firstQuery);
            var firstLoad = vm.EnsureLoadedAsync();
            await service.Started;

            // 第一次查询还在进行时切换筛选条件
            vm.Invalidate(secondQuery);
            await vm.EnsureLoadedAsync();

            service.CompleteFirst(FakeInsightService.Summary(firstQuery, fpy: 50, units: 2, firstPassOk: 1));
            await firstLoad;

            await WaitUntilAsync(() => service.Calls >= 2 && !vm.IsBusy, TimeSpan.FromSeconds(3));

            Assert.Equal("90.0%", vm.FpyText);
            Assert.NotNull(service.LastQuery);
            Assert.Equal(secondQuery.From, service.LastQuery!.From);
            Assert.Equal("M2", service.LastQuery.ModelName);
        });

    [Fact]
    public Task MixedTraceability_ShowsExcludedCount()
        => ui.RunAsync(async () =>
        {
            var query = new QualityQuery(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 2), null, null, QualityGroupBy.Day);
            var service = new FakeInsightService(_ =>
                FakeInsightService.Summary(query, fpy: 100, units: 1, firstPassOk: 1, untraceable: 2));
            var vm = new QualityInsightsViewModel(service);

            vm.Invalidate(query);
            await vm.EnsureLoadedAsync();

            Assert.True(vm.HasTraceabilityHint);
            Assert.Contains("2", vm.TraceabilityHint);
            Assert.Equal("100.0%", vm.FpyText);
        });

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        Assert.True(condition(), "Timed out waiting for the insight reload.");
    }

    /// <summary>第一次调用阻塞，用于模拟加载中切换筛选条件。</summary>
    private sealed class BlockingInsightService : QualityInsightService
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<QualityInsightSummary> _firstResult =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public BlockingInsightService() : base(null!)
        {
        }

        public Task Started => _started.Task;
        public int Calls => Volatile.Read(ref _calls);
        public QualityQuery? LastQuery { get; private set; }

        public override async Task<QualityInsightSummary> BuildAsync(
            QualityQuery query,
            CancellationToken ct = default)
        {
            int call = Interlocked.Increment(ref _calls);
            LastQuery = query;

            if (call == 1)
            {
                _started.TrySetResult();
                return await _firstResult.Task;
            }

            return FakeInsightService.Summary(query, fpy: 90, units: 10, firstPassOk: 9);
        }

        public void CompleteFirst(QualityInsightSummary summary) => _firstResult.TrySetResult(summary);
    }

    private sealed class FakeInsightService : QualityInsightService
    {
        private readonly Func<QualityQuery, QualityInsightSummary> _factory;

        public FakeInsightService(Func<QualityQuery, QualityInsightSummary> factory) : base(null!)
        {
            _factory = factory;
        }

        public override Task<QualityInsightSummary> BuildAsync(
            QualityQuery query,
            CancellationToken ct = default)
            => Task.FromResult(_factory(query));

        public static QualityInsightSummary Summary(
            QualityQuery query,
            double fpy,
            int units,
            int firstPassOk,
            int untraceable = 0)
        {
            var firstPass = new FirstPassStats(
                units, firstPassOk, units, 0, 0, 0, fpy, 100, 0, units > 0, untraceable);

            return new QualityInsightSummary(
                query.From,
                query.To,
                query.ModelName,
                units + untraceable,
                0,
                0,
                false,
                firstPass,
                Array.Empty<RetestRow>(),
                Array.Empty<EnvironmentCorrelationRow>(),
                Array.Empty<CalibrationComparisonRow>(),
                Array.Empty<MarginRow>());
        }
    }
}
