using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 校准页“按孔径真空度系数”：保存/载入、重复孔径拦截、试算预览随孔径系数变化。
/// </summary>
[Collection(WpfCollection.Name)]
public class CalibrationHoleFactorsViewModelTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_holefactor_{Guid.NewGuid():N}");

    private (CalibrationViewModel Vm, OnlineTestRepository Repo) BuildViewModel()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "hole.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        var repo = new OnlineTestRepository(factory);
        return (new CalibrationViewModel(repo), repo);
    }

    [Fact]
    public Task Save_AndReload_PersistsHoleFactors() => _ui.RunAsync(async () =>
    {
        var (vm, repo) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        ClearHoleFactors(vm);

        vm.AddHoleFactorCommand.Execute(null);
        Assert.Single(vm.HoleFactors);
        vm.HoleFactors[0].HoleSizeMm = 50;
        vm.HoleFactors[0].Factor = 1.37;

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);
        var a = await repo.GetCalibrationProfileAsync();
        Assert.True(CalibrationHoleFactors.TryParse(a.HoleFactorsJson, out var saved, out _));
        Assert.Contains(saved, x => Math.Abs(x.HoleSizeMm - 50) < 1e-6 && Math.Abs(x.Factor - 1.37) < 1e-6);

        var (reloaded, _) = BuildViewModel();
        await reloaded.LoadAsync(220, 220);
        Assert.Single(reloaded.HoleFactors);
        Assert.Equal(50, reloaded.HoleFactors[0].HoleSizeMm);
        Assert.Equal(1.37, reloaded.HoleFactors[0].Factor);
        Assert.True(reloaded.HasHoleFactors);
    });

    [Fact]
    public Task RemoveHoleFactor_ThenSave_ClearsPersistedTable() => _ui.RunAsync(async () =>
    {
        var (vm, repo) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        ClearHoleFactors(vm);
        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[0].HoleSizeMm = 23;
        vm.HoleFactors[0].Factor = 1.2;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded);

        vm.RemoveHoleFactorCommand.Execute(vm.HoleFactors[0]);
        Assert.False(vm.HasHoleFactors);
        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);
        var a = await repo.GetCalibrationProfileAsync();
        Assert.Equal(string.Empty, a.HoleFactorsJson);
    });

    [Fact]
    public Task BoxA_SavesIndependentlyOfBoxB() => _ui.RunAsync(async () =>
    {
        var (vm, repo) = BuildViewModel();
        await vm.LoadAsync(220, 220, TestBox.A);
        Assert.True(vm.IsBoxA);
        Assert.False(vm.IsBoxB);
        var (boxBBefore, _) = await repo.GetCalibrationProfilesAsync();
        ClearHoleFactors(vm);

        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[0].HoleSizeMm = 23;
        vm.HoleFactors[0].Factor = 1.3;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);

        var (boxB, boxA) = await repo.GetCalibrationProfilesAsync();
        Assert.Equal(boxBBefore.HoleFactorsJson, boxB.HoleFactorsJson);
        Assert.True(CalibrationHoleFactors.TryParse(boxA.HoleFactorsJson, out var saved, out _));
        Assert.Contains(saved, x => Math.Abs(x.HoleSizeMm - 23) < 1e-6 && Math.Abs(x.Factor - 1.3) < 1e-6);

        // 预览按当前箱型已保存值对比
        var reloaded = BuildViewModel().Vm;
        await reloaded.LoadAsync(220, 220, TestBox.A);
        Assert.True(reloaded.IsBoxA);
        Assert.Single(reloaded.HoleFactors);
        Assert.Equal(1.3, reloaded.HoleFactors[0].Factor, 6);
    });

    [Fact]
    public Task DuplicateHoleSize_BlocksSaveAndReportsReason() => _ui.RunAsync(async () =>
    {
        var (vm, repo) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        var before = (await repo.GetCalibrationProfileAsync()).HoleFactorsJson;
        ClearHoleFactors(vm);
        vm.AddHoleFactorCommand.Execute(null);
        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[0].HoleSizeMm = 50;
        vm.HoleFactors[1].HoleSizeMm = 50.0000001;

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(vm.LastSaveSucceeded);
        Assert.Contains("50", vm.StatusMessage, StringComparison.Ordinal);
        var a = await repo.GetCalibrationProfileAsync();
        Assert.Equal(before, a.HoleFactorsJson);
    });

    [Fact]
    public Task Preview_RespondsToHoleFactor_ForSampleWithHoleContext() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var (vm, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        ClearHoleFactors(vm);
        vm.AddHoleFactorCommand.Execute(null);
        vm.HoleFactors[0].HoleSizeMm = 50;
        vm.HoleFactors[0].Factor = 1.0;

        vm.SetRawSample(new CalibrationRawSample(
            Flow_Ls: AirParaCalculator.ComputeFlowLps(50, 10),
            Flow_M3Min: AirParaCalculator.ComputeFlowLps(50, 10) * 0.06,
            Power: 400,
            Current: 2,
            RawP2: 10 * AirParaCalculator.ComputeFlowLps(50, 10),
            RawEta: 10 * AirParaCalculator.ComputeFlowLps(50, 10) / 400 * 100,
            CorrectH: 10,
            FlowUnit: FlowUnit.LiterPerSecond,
            HoleSizeMm: 50));

        string Power() => vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewPower", "Open power")).AfterText;
        string Current() => vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewCurrent", "Open current")).AfterText;
        string Vacuum() => vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewFlow", "Flow")).AfterText;
        string powerBefore = Power();
        string currentBefore = Current();
        string flowBefore = Vacuum();

        vm.HoleFactors[0].Factor = 2.0;

        Assert.NotEqual(flowBefore, Vacuum());
        Assert.Equal(powerBefore, Power());
        Assert.Equal(currentBefore, Current());
        Assert.NotEqual("unchanged", vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewP2", "Suction power")).DeltaText);
        Assert.NotEqual("unchanged", vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewEta", "Efficiency")).DeltaText);
    });

    [Fact]
    public Task RuntimeConfiguration_UsesCalibrationOfRecipeSelectedBox() => _ui.RunAsync(async () =>
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "box_runtime.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        await using (var db = factory.CreateDbContext())
            await DatabaseInitializer.InitializeAsync(db);

        var repo = new OnlineTestRepository(factory);
        var model = await repo.GetActiveModelAsync();
        model.CalibrationProfileKey = CalibrationProfile.BoxAProfileKey;
        await repo.SaveOrUpdateModelAsync(model);

        var (_, boxA) = await repo.GetCalibrationProfilesAsync();
        boxA.KP2 = 3.3;
        await repo.SaveCalibrationProfileAsync(boxA);

        await using var hw = new HardwareManager();
        await using var engine = new TestEngine(
            hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource);
        await using var coordinator = new TestRuntimeCoordinator(repo, hw, engine);
        var config = await coordinator.LoadConfigurationAsync();

        Assert.Equal(CalibrationProfile.BoxAProfileKey, config.Calibration.ProfileKey);
        Assert.Equal(3.3, config.Calibration.KP2, 6);
    });

    private static void ClearHoleFactors(CalibrationViewModel vm)
    {
        while (vm.HoleFactors.Count > 0)
            vm.RemoveHoleFactorCommand.Execute(vm.HoleFactors[0]);
    }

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
