using System.Windows;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Controls;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class QualityCurveViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task LoadsReport_BuildsHoleCapabilityFeatureAndAnomalyRows()
        => ui.RunAsync(async () =>
        {
            var query = new QualityQuery(
                new DateTime(2026, 12, 4), new DateTime(2026, 12, 4), null, null, QualityGroupBy.Day);
            var service = new FakeCurveService(BuildReport(query));
            var vm = new QualityCurveViewModel(service);

            vm.Invalidate(query);
            await vm.EnsureLoadedAsync();

            Assert.True(vm.HasData);
            Assert.False(vm.HasError);
            Assert.False(vm.IsBusy);
            Assert.Contains("30", vm.SummaryText);
            var option = Assert.Single(vm.GroupOptions);
            Assert.Same(option, vm.SelectedGroup);
            Assert.Contains("v1", vm.GroupSummaryText);

            Assert.True(vm.HasHoles);
            Assert.Equal(2, vm.Holes.Count);
            Assert.Contains("Ø50", vm.Holes[0].HoleText);
            Assert.Contains("±", vm.Holes[0].FlowText);

            Assert.True(vm.HasCapabilities);
            var cap = Assert.Single(vm.Capabilities);
            Assert.Equal("1.500", cap.CpkText);
            Assert.Contains("L/s", cap.LimitsText);

            Assert.True(vm.HasFeatures);
            Assert.Single(vm.Features);

            Assert.True(vm.HasAnomalies);
            var anomaly = Assert.Single(vm.Anomalies);
            Assert.Contains("16", anomaly.DetailText);
            Assert.False(string.IsNullOrWhiteSpace(anomaly.KindText));

            // XAML 加载与绑定不抛异常
            var view = new QualityCurveView { DataContext = vm };
            view.Measure(new Size(1400, 1600));
            view.Arrange(new Rect(0, 0, 1400, 1600));
            view.UpdateLayout();
        });

    [Fact]
    public Task EmptyReport_ShowsNoCurveHint()
        => ui.RunAsync(async () =>
        {
            var query = new QualityQuery(
                new DateTime(2026, 12, 4), new DateTime(2026, 12, 4), null, null, QualityGroupBy.Day);
            var service = new FakeCurveService(QualityCurveReport.Empty(
                query.From, query.To, null, null, totalRecords: 3, formalRecords: 3));
            var vm = new QualityCurveViewModel(service);

            vm.Invalidate(query);
            await vm.EnsureLoadedAsync();

            Assert.False(vm.HasData);
            Assert.False(string.IsNullOrWhiteSpace(vm.EmptyHint));
            Assert.Empty(vm.Holes);
        });

    private static QualityCurveReport BuildReport(QualityQuery query)
    {
        const string specKey = "v2:test";
        var holes = new[]
        {
            new CurveHoleStat(50, TestSteps.Open, 30, 60, 1.2, 180, 4, 25, 1.1, 2, 0.2),
            new CurveHoleStat(0, TestSteps.Vac, 30, 0, 0, 0, 0, 0, 0, 25, 0.5)
        };
        var capabilities = new[]
        {
            new CurveHoleCapabilityRow(
                "M1", 50, TestSteps.Open, QualityCurveKeys.MetricFlow, "L/s",
                30, 60, 1.2, 40, 80, 1.7, 1.5, 1.6, 1.4, specKey)
        };
        var features = new[]
        {
            new CurveFeatureRow(QualityCurveKeys.FeatureMaxFlow, "L/s", 30, 65, 1.1, 63, 67, 63.5, 66.5, specKey)
        };
        var anomalies = new[]
        {
            new CurveAnomalyRow(
                QualityCurveKeys.AnomalyMissingHole, "R-1", "SN-1", query.From.AddHours(8), "M1", specKey,
                null, 16, null, null, "Curve point for hole 16 mm is missing")
        };
        var counts = new[] { new CurveAnomalyCount(QualityCurveKeys.AnomalyMissingHole, 1) };
        var group = new CurveGroupSummary(
            "M1\u001FCN\u001F" + specKey, "M1", "CN", specKey, "v1", query.From.AddHours(8),
            "L/s", "kPa", 30, 30, 0, holes, capabilities, features, anomalies, 1, counts);
        return new QualityCurveReport(
            query.From, query.To, null, null, 30, 30, 0, 30, 0, new[] { group });
    }

    private sealed class FakeCurveService(QualityCurveReport report) : QualityCurveService(null!)
    {
        public override Task<QualityCurveReport> BuildAsync(QualityQuery query, CancellationToken ct = default)
            => Task.FromResult(report);
    }
}
