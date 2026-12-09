using System.Windows;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Controls;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class QualityAdvancedViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task AppliesAllSectionsAndSelectsDistribution()
        => ui.RunAsync(async () =>
        {
            var query = new QualityQuery(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 7), null, null, QualityGroupBy.Day);
            var summary = BuildSummary(query);
            var vm = new QualityAdvancedViewModel(new FakeAdvancedService(summary));

            vm.Invalidate(query);
            await vm.EnsureLoadedAsync();

            Assert.True(vm.HasData);
            Assert.True(vm.HasChanges);
            Assert.True(vm.HasPatterns);
            Assert.True(vm.HasPairs);
            Assert.True(vm.HasEvents);
            Assert.True(vm.HasTimeline);
            Assert.True(vm.HasTrends);
            Assert.True(vm.HasDistributions);

            Assert.Equal(2, vm.Timeline.Count);
            var device = Assert.Single(vm.Timeline.Where(x => x.IsDeviceEvent));
            Assert.Contains("-40.0", device.ImpactText);
            Assert.True(device.IsDeclined);

            var change = Assert.Single(vm.ChangeComparisons);
            Assert.Equal("M1", change.ModelName);
            Assert.True(change.IsImproved);
            Assert.Contains("+", change.YieldDeltaText);

            var pattern = Assert.Single(vm.DefectPatterns);
            Assert.Contains("+", pattern.PatternText);
            Assert.Equal("50.0%", pattern.PercentText);

            var trend = Assert.Single(vm.TrendForecasts);
            Assert.True(trend.IsHigh);
            Assert.Equal("0.8", trend.ForecastCpkText);

            Assert.False(string.IsNullOrWhiteSpace(vm.DowntimeText));
            Assert.NotNull(vm.SelectedDistribution);
            Assert.True(vm.HasBins);
            Assert.Equal(2, vm.DistributionBins.Count);

            var view = new QualityAdvancedView { DataContext = vm };
            view.Measure(new Size(1400, 1200));
            view.Arrange(new Rect(0, 0, 1400, 1200));
            view.UpdateLayout();
        });

    private static QualityAdvancedSummary BuildSummary(QualityQuery query)
    {
        var changedAt = new DateTime(2026, 12, 3, 10, 0, 0);
        var distribution = new DistributionRow(
            ModelName: "M1",
            ItemKey: QualityStatisticsKeys.ItemFlow,
            Unit: "L/s",
            Count: 10,
            Mean: 50,
            StdDev: 2,
            Min: 45,
            Max: 55,
            P5: 46,
            P95: 54,
            Lsl: 40,
            Usl: 60,
            NgCount: 0,
            Bins: new[]
            {
                new DistributionBin(45, 50, 4),
                new DistributionBin(50, 55, 6)
            });

        return new QualityAdvancedSummary(
            query.From,
            query.To,
            null,
            RecordsAnalyzed: 20,
            ChangeComparisons: new[]
            {
                new ChangeComparisonRow(
                    "M1", changedAt, new[] { QualityStatisticsKeys.ItemFlow },
                    BeforeCount: 10, AfterCount: 12, BeforeOk: 9, AfterOk: 12,
                    TopItemKey: QualityStatisticsKeys.ItemFlow, TopItemUnit: "L/s",
                    BeforeItemMean: 50, AfterItemMean: 51, ItemDeltaPercentOfWidth: 10)
            },
            DefectPatterns: new[]
            {
                new DefectPatternRow(
                    new[] { QualityStatisticsKeys.ItemFlow, QualityStatisticsKeys.ItemPower },
                    Count: 2, PercentOfNg: 50, Models: new[] { "M1" })
            },
            DefectPairs: new[]
            {
                new DefectPairRow(QualityStatisticsKeys.ItemFlow, QualityStatisticsKeys.ItemPower, 2, 50)
            },
            DeviceEventPareto: new[]
            {
                new DeviceEventParetoRow(nameof(DeviceKind.Io), nameof(DeviceEventKind.Disconnected), 3, 60, 60)
            },
            Downtime: new DowntimeSummary(2, 35, 17.5, 25, changedAt),
            TrendForecasts: new[]
            {
                new TrendForecastRow(
                    "M1", QualityStatisticsKeys.ItemFlow, "L/s",
                    SampleCount: 20, BucketCount: 5,
                    CurrentCpk: 1.2, ForecastCpk: 0.8, CpkDeltaPerDay: -0.02,
                    CurrentP5MarginPercent: 6, ForecastP5MarginPercent: 2, MarginDeltaPerDay: -0.1,
                    Risk: TrendRiskLevel.High)
            },
            Distributions: new[] { distribution })
        {
            Timeline = new[]
            {
                new QualityTimelineEntry(
                    Kind: QualityTimelineEntryKind.DeviceEvent,
                    At: changedAt.AddMinutes(5),
                    Until: null,
                    ModelName: string.Empty,
                    LineNum: null,
                    Device: nameof(DeviceKind.Io),
                    EventKind: nameof(DeviceEventKind.Disconnected),
                    Message: "offline",
                    Total: 0,
                    Ok: 0,
                    Ng: 0,
                    BeforeTotal: 10,
                    BeforeOk: 9,
                    AfterTotal: 10,
                    AfterOk: 5,
                    ChangedKeys: Array.Empty<string>()),
                new QualityTimelineEntry(
                    Kind: QualityTimelineEntryKind.SpecChange,
                    At: changedAt,
                    Until: null,
                    ModelName: "M1",
                    LineNum: 1,
                    Device: string.Empty,
                    EventKind: string.Empty,
                    Message: string.Empty,
                    Total: 0,
                    Ok: 0,
                    Ng: 0,
                    BeforeTotal: 10,
                    BeforeOk: 9,
                    AfterTotal: 12,
                    AfterOk: 12,
                    ChangedKeys: new[] { QualityStatisticsKeys.ItemFlow })
            }
        };
    }

    private sealed class FakeAdvancedService(QualityAdvancedSummary summary) : QualityAdvancedAnalysisService(null!)
    {
        private readonly QualityAdvancedSummary _summary = summary;

        public override Task<QualityAdvancedSummary> BuildAsync(QualityQuery query, CancellationToken ct = default)
            => Task.FromResult(_summary);
    }
}
