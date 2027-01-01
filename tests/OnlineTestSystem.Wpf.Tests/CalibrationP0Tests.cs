using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 标定模块 P0 易用性/防错：标准值反算、恢复默认标定、大幅变更二次确认、箱型标准提示。
/// </summary>
[Collection(WpfCollection.Name)]
public class CalibrationP0Tests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_calp0_{Guid.NewGuid():N}");
    private int _dbIndex;

    private (CalibrationViewModel Vm, OnlineTestRepository Repo) BuildViewModel()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, $"calp0_{_dbIndex++}.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        var repo = new OnlineTestRepository(factory);
        return (new CalibrationViewModel(repo), repo);
    }

    [Fact]
    public Task Calculator_FillsScalarFactorUsingReferenceDividedByMeasured() => _ui.RunAsync(async () =>
    {
        var (vm, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);

        vm.SelectedCalcTarget = vm.CalcTargets.Single(t => t.Key == nameof(CalibrationViewModel.KOpenQ));
        vm.CalcStandardText = "105";
        vm.CalcMeasuredText = "100";
        vm.ApplyCalculatedFactorCommand.Execute(null);

        Assert.Equal(1.05, vm.KOpenQ, 6);
        Assert.Contains("1.05", vm.StatusMessage, StringComparison.Ordinal);
    });

    [Fact]
    public Task Calculator_HoleFactor_AddsMissingRowAndReusesExistingRow() => _ui.RunAsync(async () =>
    {
        var (vm, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);

        vm.SelectedCalcTarget = vm.CalcTargets.Single(t => t.Key == CalibrationViewModel.HoleFactorCalcKey);
        vm.CalcHoleSizeText = "12.5";
        vm.CalcStandardText = "2";
        vm.CalcMeasuredText = "4";
        vm.ApplyCalculatedFactorCommand.Execute(null);

        var row = Assert.Single(vm.HoleFactors, r => Math.Abs(r.HoleSizeMm - 12.5) < 1e-6);
        Assert.Equal(0.5, row.Factor, 6);

        vm.CalcStandardText = "3";
        vm.ApplyCalculatedFactorCommand.Execute(null);

        var updated = Assert.Single(vm.HoleFactors, r => Math.Abs(r.HoleSizeMm - 12.5) < 1e-6);
        Assert.Equal(0.75, updated.Factor, 6);
        Assert.Single(vm.HoleFactors.Where(r => Math.Abs(r.HoleSizeMm - 12.5) < 1e-6));
    });

    [Fact]
    public Task Calculator_InvalidInput_DoesNotChangeForm() => _ui.RunAsync(async () =>
    {
        var (vm, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        double before = vm.KOpenQ;

        vm.SelectedCalcTarget = vm.CalcTargets.Single(t => t.Key == nameof(CalibrationViewModel.KOpenQ));
        vm.CalcStandardText = "0";
        vm.CalcMeasuredText = "100";
        vm.ApplyCalculatedFactorCommand.Execute(null);

        Assert.Equal(before, vm.KOpenQ);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    });

    [Fact]
    public Task LoadDefaults_RestoresScalarsAndLegacyHoleTable() => _ui.RunAsync(async () =>
    {
        var (vm, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        vm.KOpenQ = 2.0;
        vm.KShutH = 1.3;
        while (vm.HoleFactors.Count > 0)
            vm.RemoveHoleFactorCommand.Execute(vm.HoleFactors[0]);
        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[0].HoleSizeMm = 99;
        vm.HoleFactors[0].Factor = 1.8;

        vm.LoadDefaultCalibrationCommand.Execute(null);

        Assert.Equal(1.0, vm.KOpenQ);
        Assert.Equal(1.0, vm.KShutH);
        Assert.Equal(1.0, vm.KP2);
        Assert.Equal(1.0, vm.KEta);
        Assert.Equal(LegacyCalibrationDefaults.BoxBHoleFactors.Count, vm.HoleFactors.Count);
        Assert.All(LegacyCalibrationDefaults.BoxBHoleFactors, entry =>
            Assert.Contains(vm.HoleFactors, r =>
                Math.Abs(r.HoleSizeMm - entry.HoleSizeMm) < 1e-6 && Math.Abs(r.Factor - entry.Factor) < 1e-6));
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    });

    [Fact]
    public Task LargeScalarChange_NeedsSecondConfirmBeforeSaving() => _ui.RunAsync(async () =>
    {
        var (vm, repo) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        vm.KOpenQ = 2.0; // +100% 超过 20% 阈值

        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.False(vm.LastSaveSucceeded);
        Assert.Equal(1.0, (await repo.GetCalibrationProfilesAsync()).BoxB.KOpenQ, 6);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));

        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);
        Assert.Equal(2.0, (await repo.GetCalibrationProfilesAsync()).BoxB.KOpenQ, 6);
    });

    [Fact]
    public Task HoleFactorJump_NeedsSecondConfirmBeforeSaving() => _ui.RunAsync(async () =>
    {
        var (vm, repo) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        while (vm.HoleFactors.Count > 0)
            vm.RemoveHoleFactorCommand.Execute(vm.HoleFactors[0]);
        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[0].HoleSizeMm = 10;
        vm.HoleFactors[0].Factor = 1.0;
        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[1].HoleSizeMm = 20;
        vm.HoleFactors[1].Factor = 1.6; // 相邻比值 1.6 > 1.5
        string beforeJson = (await repo.GetCalibrationProfilesAsync()).BoxB.HoleFactorsJson;

        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.False(vm.LastSaveSucceeded);
        Assert.Equal(beforeJson, (await repo.GetCalibrationProfilesAsync()).BoxB.HoleFactorsJson);

        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);
        Assert.NotEqual(beforeJson, (await repo.GetCalibrationProfilesAsync()).BoxB.HoleFactorsJson);
    });

    [Fact]
    public Task BoxStandardText_ShowsMatchingStandardAndUnits() => _ui.RunAsync(async () =>
    {
        var (vm, _) = BuildViewModel();
        await vm.LoadAsync(220, 220, TestBox.A);
        Assert.True(vm.IsBoxA);
        Assert.Contains("ASTM F558", vm.BoxStandardText, StringComparison.Ordinal);
        Assert.Contains("CFM", vm.BoxStandardText, StringComparison.Ordinal);

        await vm.LoadAsync(220, 220, TestBox.B);
        Assert.True(vm.IsBoxB);
        Assert.Contains("62885", vm.BoxStandardText, StringComparison.Ordinal);
        Assert.Contains("L/s", vm.BoxStandardText, StringComparison.Ordinal);
    });

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AppDbContext(options));
    }
}
