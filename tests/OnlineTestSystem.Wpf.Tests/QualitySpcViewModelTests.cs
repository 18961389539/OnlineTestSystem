using System.Windows;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views.Controls;

namespace OnlineTestSystem.Wpf.Tests;

[Collection(WpfCollection.Name)]
public class QualitySpcViewModelTests(WpfDispatcherFixture ui)
{
    [Fact]
    public Task AppliesReport_WarnsAndExposesChartsAndViolations()
        => ui.RunAsync(async () =>
        {
            var query = new QualityQuery(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 3), null, null, QualityGroupBy.Day);
            var vm = new QualitySpcViewModel(new FakeSpcService(BuildReport(query)));

            vm.Invalidate(query);
            await vm.EnsureLoadedAsync();

            Assert.True(vm.HasData);
            Assert.False(vm.HasError);
            Assert.Contains("12", vm.ScopeText);
            Assert.False(string.IsNullOrWhiteSpace(vm.ScopeHint));

            var group = Assert.Single(vm.Groups);
            Assert.Equal("M1", group.ModelName);
            Assert.Equal("CN", group.Standard);
            Assert.Equal("v1", group.VersionLabel);
            Assert.NotNull(vm.SelectedGroup);
            Assert.NotNull(vm.SelectedItem);
            Assert.True(vm.HasItem);

            Assert.True(vm.HasWarnings);
            var warning = Assert.Single(vm.TrendWarnings);
            Assert.False(string.IsNullOrWhiteSpace(warning.Text));
            Assert.Contains("-3.5", warning.MetricText);
            Assert.False(string.IsNullOrWhiteSpace(warning.ScopeText));
            Assert.Equal("QaSpcCauseVacuumDown", warning.Source.SuggestedActionKey);

            // 规格限与控制限分开呈现
            Assert.Contains("LSL 0", vm.SpecLimitText);
            Assert.Contains("USL 50", vm.SpecLimitText);
            Assert.Contains("UCL", vm.ControlLimitText);
            Assert.Contains("Cp", vm.CapabilityText);
            Assert.Contains("Cpk", vm.CapabilityText);
            Assert.Contains("Pp", vm.CapabilityText);
            Assert.Contains("Ppk", vm.CapabilityText);
            Assert.True(vm.HasSampleWarning);
            Assert.False(string.IsNullOrWhiteSpace(vm.SampleWarningText));

            // 控制图与异常点
            Assert.NotNull(vm.ISeries);
            Assert.NotNull(vm.MrSeries);
            Assert.NotNull(vm.EwmaSeries);
            Assert.NotNull(vm.CusumSeries);
            Assert.True(vm.HasXbarCharts);
            Assert.True(vm.HasViolations);
            var violation = Assert.Single(vm.Violations);
            Assert.Equal("R-11", violation.RecordId);
            Assert.Equal("I", violation.ChartText);
            Assert.Contains("20.6", violation.LimitText);

            Assert.True(vm.HasCorrelations);
            Assert.Contains(vm.Correlations, x => x.NeedsAttention);
            Assert.True(vm.HasShifts);
            Assert.True(vm.HasShiftDeltas);
            Assert.True(vm.HasPareto);
            Assert.Single(vm.Pareto);

            // XAML 加载与绑定不抛异常
            var view = new QualitySpcView { DataContext = vm };
            view.Measure(new Size(1400, 1600));
            view.Arrange(new Rect(0, 0, 1400, 1600));
            view.UpdateLayout();
        });

    [Fact]
    public Task AnomalyPoint_DrillsDownToExactRecordAndWarningToWindow()
        => ui.RunAsync(async () =>
        {
            var query = new QualityQuery(
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 3), null, null, QualityGroupBy.Day);
            var vm = new QualitySpcViewModel(new FakeSpcService(BuildReport(query)));
            QualityDrilldownRequest? captured = null;
            vm.DrilldownRequested = request =>
            {
                captured = request;
                return Task.CompletedTask;
            };

            vm.Invalidate(query);
            await vm.EnsureLoadedAsync();
            Assert.NotNull(vm.SelectedItem);

            var violation = Assert.Single(vm.Violations);
            vm.DrillDownViolationCommand.Execute(violation);

            Assert.NotNull(captured);
            Assert.Equal(QualityDrilldownSource.Spc, captured!.Source);
            Assert.Equal("R-11", captured.RecId);
            Assert.Equal("M1", captured.ModelName);
            Assert.Equal("CN", captured.Standard);
            Assert.Equal("Vacuum", captured.ItemKey);
            Assert.True(captured.ToExclusive > captured.FromInclusive);

            captured = null;
            vm.DrillDownWarningCommand.Execute(vm.TrendWarnings[0]);
            Assert.NotNull(captured);
            Assert.Null(captured!.RecId);
            Assert.Equal("Vacuum", captured.ItemKey);
            Assert.Equal(new DateTime(2026, 12, 2, 9, 30, 0), captured.FromInclusive);
            Assert.Equal(new DateTime(2026, 12, 2, 10, 0, 0), captured.ToExclusive);

            // 点击预警卡片定位到对应分组与测量项
            vm.OpenWarningCommand.Execute(vm.TrendWarnings[0]);
            Assert.NotNull(vm.SelectedItem);
            Assert.Equal("Vacuum", vm.SelectedItem!.ItemKey);
        });

    [Fact]
    public Task QualityStatsViewModel_ExposesSpcTab()
        => ui.RunAsync(() =>
        {
            var factory = new InMemoryDbFactory();
            var repo = new OnlineTestRepository(factory);
            var stats = new QualityStatisticsService(factory);
            var spcService = new TrackedSpcService(factory);
            var vm = new QualityStatsViewModel(
                repo, stats, null, null, null, null, null, spcService);

            Assert.NotNull(vm.Spc);
            Assert.False(vm.Spc!.HasData);
            Assert.False(vm.Spc.HasError);

            vm.ShowSpcTabCommand.Execute(null);
            Assert.Equal(5, vm.SelectedTabIndex);

            vm.ShowCapabilityTabCommand.Execute(null);
            Assert.Equal(2, vm.SelectedTabIndex);

            return Task.CompletedTask;
        });

    private static SpcReport BuildReport(QualityQuery query)
    {
        var start = new DateTime(2026, 12, 2, 9, 0, 0);
        var iPoints = new List<SpcPlotPoint>();
        var mrPoints = new List<SpcPlotPoint>();
        for (int i = 0; i < 12; i++)
        {
            bool bad = i == 11;
            double value = i == 11 ? 22.0 : 20 + (i % 2 == 0 ? 0.2 : -0.2);
            iPoints.Add(new SpcPlotPoint(
                i,
                start.AddMinutes(i),
                value,
                $"R-{i}",
                bad,
                bad ? SpcRuleKeys.BeyondLimits : SpcRuleKeys.None));
            if (i > 0)
            {
                bool mrBad = i == 11;
                mrPoints.Add(new SpcPlotPoint(
                    i - 1,
                    start.AddMinutes(i),
                    mrBad ? 2.2 : 0.4,
                    $"R-{i}",
                    mrBad,
                    mrBad ? SpcRuleKeys.MovingRange : SpcRuleKeys.None));
            }
        }

        var violations = new List<SpcViolation>
        {
            new(
                SpcChartKind.Individual,
                "I",
                11,
                start.AddMinutes(11),
                "R-11",
                22.0,
                20.6,
                "UCL",
                SpcRuleKeys.BeyondLimits,
                "Vacuum: I=22 above UCL=20.6")
        };

        var xbarPoints = new List<SpcPlotPoint>
        {
            new(0, start.AddMinutes(4), 20.0, "R-4", false, SpcRuleKeys.None) { RecordIds = new[] { "R-0", "R-1", "R-2", "R-3", "R-4" } },
            new(1, start.AddMinutes(9), 20.1, "R-9", false, SpcRuleKeys.None) { RecordIds = new[] { "R-5", "R-6", "R-7", "R-8", "R-9" } }
        };
        var rangePoints = new List<SpcPlotPoint>
        {
            new(0, start.AddMinutes(4), 0.4, "R-4", false, SpcRuleKeys.None) { RecordIds = new[] { "R-0", "R-1", "R-2", "R-3", "R-4" } },
            new(1, start.AddMinutes(9), 0.4, "R-9", false, SpcRuleKeys.None) { RecordIds = new[] { "R-5", "R-6", "R-7", "R-8", "R-9" } }
        };

        var individual = new SpcControlSeries(SpcChartKind.Individual, "I", 12, 1, 20.0, 20.6, 19.4, true, 10, iPoints);
        var movingRange = new SpcControlSeries(SpcChartKind.MovingRange, "MR", 12, 1, 0.4, 1.3, 0, true, 10, mrPoints);
        var xbar = new SpcControlSeries(SpcChartKind.Xbar, "Xbar", 2, 5, 20.05, 20.55, 19.55, false, 20, xbarPoints);
        var range = new SpcControlSeries(SpcChartKind.Range, "R", 2, 5, 0.4, 0.85, 0, false, 20, rangePoints);
        var ewma = new SpcControlSeries(SpcChartKind.Ewma, "EWMA", 12, 1, 20.05, 20.3, 19.8, true, 10, iPoints);
        var cusum = new SpcControlSeries(SpcChartKind.Cusum, "CUSUM", 12, 1, 0, 0.8, 0, true, 10, iPoints);

        var capability = new SpcCapabilitySummary(
            12, 20.0, 0.2, 0.25, 0, 50,
            Cp: 1.5, Cpk: 1.4, Pp: 1.3, Ppk: 1.2,
            HasSpecLimits: true, HasEnoughSamples: false, RecommendedSamples: 30);
        var normality = new SpcNormalitySummary(
            12, 0.1, -0.2, 0.5, 0.2, SpcNormalityVerdict.NotEvaluated, false, 20);

        var item = new SpcItemAnalysis(
            ItemKey: QualityStatisticsKeys.ItemVacuum,
            Unit: "kPa",
            SampleCount: 12,
            Lsl: 0,
            Usl: 50,
            Capability: capability,
            Normality: normality,
            Individual: individual,
            MovingRange: movingRange,
            Xbar: xbar,
            Range: range,
            Ewma: ewma,
            Cusum: cusum,
            Violations: violations);

        var warning = new SpcTrendWarning(
            ModelName: "M1",
            Standard: "CN",
            SpecVersionKey: "v-key",
            VersionLabel: "v1",
            ItemKey: QualityStatisticsKeys.ItemVacuum,
            Unit: "kPa",
            WindowStart: start.AddMinutes(30),
            WindowEndExclusive: start.AddHours(1),
            RecentCount: 50,
            BaselineCount: 30,
            TotalCount: 80,
            RecentMean: 19.3,
            BaselineMean: 20.0,
            DeltaPercent: -3.5,
            Lsl: 0,
            Usl: 50,
            StillInSpec: true,
            IsDecreasing: true,
            SuggestedActionKey: "QaSpcCauseVacuumDown",
            Message: "vacuum drift");

        var shifts = new SpcShiftComparison(
            Rows: new[]
            {
                new SpcShiftRow("Day", 20, 20, 0, new[] { new SpcShiftItemStat(QualityStatisticsKeys.ItemVacuum, 20, 20.0) }),
                new SpcShiftRow("Night", 20, 18, 2, new[] { new SpcShiftItemStat(QualityStatisticsKeys.ItemVacuum, 20, 20.4) })
            },
            Deltas: new[]
            {
                new SpcShiftDelta(QualityStatisticsKeys.ItemVacuum, 20.0, 20.4, 0.8)
            },
            ShiftStartHour: 8,
            ShiftLengthHours: 12);

        var correlations = new[]
        {
            new SpcCorrelationRow(QualityStatisticsKeys.ItemPower, QualityStatisticsKeys.ItemVacuum, 30, 0.85, 0.001, true, 20),
            new SpcCorrelationRow(QualityStatisticsKeys.ItemPower, QualityStatisticsKeys.ItemFlow, 12, -0.1, 0.7, false, 20),
            new SpcCorrelationRow(QualityStatisticsKeys.ItemVacuum, QualityStatisticsKeys.ItemFlow, 12, 0.05, 0.9, false, 20),
            new SpcCorrelationRow(QualityStatisticsKeys.ItemPower, QualityStatisticsKeys.ItemCurrent, 12, 0.3, 0.3, false, 20)
        };

        var group = new SpcGroupAnalysis(
            GroupKey: "M1\u001FCN\u001Fv-key",
            ModelName: "M1",
            Standard: "CN",
            SpecVersionKey: "v-key",
            VersionLabel: "v1",
            SpecFrom: start,
            RecordCount: 12,
            NgCount: 1,
            Items: new[] { item },
            NgReasons: new[] { new SpcParetoRow(QualityStatisticsKeys.ItemVacuum, 1, 100, 100) },
            Shifts: shifts,
            Correlations: correlations);

        var scope = new SpcDataScope(15, 12, ExcludedSimulation: 2, ExcludedEquipment: 1, ExcludedInvalid: 0);
        return new SpcReport(
            query.From,
            query.To,
            null,
            null,
            scope,
            new[] { group },
            new[] { warning },
            SpcOptions.Default);
    }

    private sealed class FakeSpcService(SpcReport report) : QualitySpcService(null!)
    {
        public override Task<SpcReport> BuildAsync(QualityQuery query, SpcOptions? options = null, CancellationToken ct = default)
            => Task.FromResult(report);
    }

    private sealed class TrackedSpcService(IDbContextFactory<AppDbContext> factory) : QualitySpcService(factory);

    private sealed class InMemoryDbFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options =
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options;

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }
}
