using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 标定试算预览与"恢复上次标定"的契约。
/// <para>
/// 试算的价值全在"和实际判定用同一份公式"，所以这里不仅验证界面会生成 5 行，
/// 还验证两点：<b>系数没改时预览必须显示"不变"</b>（否则说明预览算的是另一套东西），
/// 以及 <b>改了不参与换算的系数时预览不动</b>（KShutH / KRpm 当前不参与判定）。
/// </para>
/// </summary>
[Collection(WpfCollection.Name)]
public class CalibrationPreviewTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_calpreview_{Guid.NewGuid():N}");

    private CalibrationViewModel BuildViewModel()
    {
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "calpreview.db")}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        return new CalibrationViewModel(new OnlineTestRepository(factory));
    }

    private static CalibrationRawSample Sample() => new(
        Flow_Ls: 12.345,
        Flow_M3Min: 0.7407,
        Power: 456.7891,
        Current: 2.3456,
        RawP2: 98.7654,
        RawEta: 21.6042,
        CorrectH: 12.3456,
        FlowUnit: FlowUnit.LiterPerSecond);

    [Fact]
    public Task NoSample_ShowsNothingButTheReason() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel();

        Assert.False(vm.HasPreview);
        Assert.Empty(vm.PreviewLines);
        Assert.False(string.IsNullOrWhiteSpace(vm.PreviewNote));
    });

    [Fact]
    public Task UnchangedCoefficients_PreviewSaysUnchanged() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel();
        vm.SetRawSample(Sample());

        Assert.True(vm.HasPreview);
        Assert.Equal(5, vm.PreviewLines.Count);
        // 表单等于已保存值（默认 1.0）时，任何一项都不该显示变化
        Assert.All(vm.PreviewLines, line => Assert.False(line.IsLargeChange));
        Assert.All(vm.PreviewLines, line => Assert.Equal(line.BeforeText, line.AfterText));
    });

    [Fact]
    public Task ChangingFlowCoefficient_MovesOnlyTheFlowLine() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel();
        vm.SetRawSample(Sample());

        string powerBefore = vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewPower", "Open power")).AfterText;

        vm.KOpenQ = 1.05;

        var flow = vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewFlow", "Flow"));
        Assert.NotEqual(flow.BeforeText, flow.AfterText);
        Assert.Contains("+5", flow.DeltaText, StringComparison.Ordinal);
        Assert.True(flow.IsLargeChange); // 5% 整好落在"值得看一眼"的门槛上

        // 其它项不受影响：一个系数只作用一处
        Assert.Equal(powerBefore,
            vm.PreviewLines.Single(l => l.Label == Loc.T("CalPreviewPower", "Open power")).AfterText);
    });

    [Fact]
    public Task InertCoefficients_DoNotMoveThePreview() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel();
        vm.SetRawSample(Sample());

        var before = vm.PreviewLines.Select(l => l.AfterText).ToArray();

        // KShutH 只作用于全闭步骤的采集压力，KRpm 当前没有任何计算引用
        vm.KShutH = 3.0;
        vm.KRpm = 0.5;

        Assert.Equal(before, vm.PreviewLines.Select(l => l.AfterText).ToArray());
    });

    [Fact]
    public Task UnitSwitch_UsesTheConfiguredFlowUnit() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel();

        vm.SetRawSample(Sample());               // L/s
        string litresText = vm.PreviewLines.First().AfterText;

        vm.SetRawSample(Sample() with { FlowUnit = FlowUnit.CubicMeterPerMinute }); // m³/min
        string cubicText = vm.PreviewLines.First().AfterText;

        Assert.EndsWith("L/s", litresText, StringComparison.Ordinal);
        Assert.EndsWith("m³/min", cubicText, StringComparison.Ordinal);
        Assert.NotEqual(litresText, cubicText);
    });

    [Fact]
    public Task PreviewSampleInfo_ShowsProvenance_AndNoMismatchForMatchingStandard() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel();
        vm.SetRawSample(Sample() with
        {
            RecordedAt = new DateTime(2027, 1, 1, 14, 20, 0),
            ModelName = "C3003-B3",
            SerialNumber = "SN-0001",
            HoleSizeMm = 50
        });

        Assert.Contains("C3003-B3", vm.PreviewSampleInfo, StringComparison.Ordinal);
        Assert.Contains("SN-0001", vm.PreviewSampleInfo, StringComparison.Ordinal);
        Assert.Contains("50", vm.PreviewSampleInfo, StringComparison.Ordinal);
        Assert.Contains("L/s", vm.PreviewSampleInfo, StringComparison.Ordinal);
        Assert.False(vm.IsPreviewSampleMismatch);
        Assert.Equal(string.Empty, vm.PreviewSampleMismatchWarning);
    });

    [Fact]
    public Task PreviewSampleMismatch_WarnsWhenSampleStandardDiffersFromSelectedBox() => _ui.RunAsync(async () =>
    {
        var vm = BuildViewModel();
        await vm.LoadAsync(220, 220, TestBox.B);
        Assert.False(vm.HasUnsavedChanges); // 刚载入不应显示未保存修改
        // 选中 B 箱（IEC）；样本却是按 A 箱（ASTM）标准测得的
        vm.SetRawSample(Sample() with { IsAstm = true });

        Assert.True(vm.IsPreviewSampleMismatch);
        Assert.False(string.IsNullOrWhiteSpace(vm.PreviewSampleMismatchWarning));
        Assert.Contains("ASTM", vm.PreviewSampleMismatchWarning, StringComparison.Ordinal);

        // 切到 A 箱后标准一致，提醒消失
        vm.ConfirmHandler = (_, _) => true;
        vm.IsBoxA = true;
        Assert.False(vm.IsPreviewSampleMismatch);
        Assert.Equal(string.Empty, vm.PreviewSampleMismatchWarning);

        // 清空样本后来源与提醒一并清空
        vm.SetRawSample(null);
        Assert.Equal(string.Empty, vm.PreviewSampleInfo);
        Assert.False(vm.IsPreviewSampleMismatch);
        Assert.Equal(string.Empty, vm.PreviewSampleMismatchWarning);
    });

    [Fact]
    public Task MissingAuditService_SaysUnavailable_NotSilentlyNothing() => _ui.RunAsync(async () =>
    {
        await Task.CompletedTask;
        var vm = BuildViewModel(); // 未注入 AuditService

        await vm.RestoreLastCalibrationCommand.ExecuteAsync(null);

        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    });

    [Fact]
    public void AuditSnapshot_RoundTripsThroughTheSameSerializerUsedByAudit()
    {
        // 审计写入走 AuditDiff.ToJson，恢复必须能按同样形状读回来；
        // 少一个字段就会"恢复出 0 系数"，那比不能恢复更危险。
        var profile = new CalibrationProfile
        {
            ProfileKey = "Amend3a",
            StandardVoltage = 223,
            KShutH = 1.37,
            KOpenQ = 1.05,
            KOpenPow = 0.98,
            KOpenCur = 1.01,
            KP2 = 1.02,
            KEta = 1.03,
            KRpm = 1.04,
            HoleFactorsJson = CalibrationHoleFactors.Serialize(new[]
            {
                new CalibrationHoleFactor(50, 1.37),
                new CalibrationHoleFactor(19, 1.109)
            })
        };

        // AuditDiff.ToJson 的入参是可空的 object，这里显式断言非空，避免 CS8600
        string? json = AuditDiff.ToJson(profile);
        Assert.NotNull(json);
        var parsed = CalibrationViewModel.TryParseSnapshot(json);

        Assert.NotNull(parsed);
        Assert.Equal(profile.StandardVoltage, parsed!.StandardVoltage);
        Assert.Equal(profile.KShutH, parsed.KShutH);
        Assert.Equal(profile.KOpenQ, parsed.KOpenQ);
        Assert.Equal(profile.KOpenPow, parsed.KOpenPow);
        Assert.Equal(profile.KOpenCur, parsed.KOpenCur);
        Assert.Equal(profile.KP2, parsed.KP2);
        Assert.Equal(profile.KEta, parsed.KEta);
        Assert.Equal(profile.KRpm, parsed.KRpm);
        Assert.Equal(profile.HoleFactorsJson, parsed.HoleFactorsJson);
    }

    [Fact]
    public void TryParseSnapshot_LegacySnapshotWithoutHoleFactors_IsStillUsable()
    {
        const string legacy = "{\"ProfileKey\":\"Amend3a\",\"StandardVoltage\":220,\"KShutH\":1,\"KOpenQ\":1,\"KOpenPow\":1,\"KOpenCur\":1,\"KP2\":1,\"KEta\":1,\"KRpm\":1}";
        var parsed = CalibrationViewModel.TryParseSnapshot(legacy);
        Assert.NotNull(parsed);
        Assert.Equal(string.Empty, parsed!.HoleFactorsJson);
    }

    [Fact]
    public void TryParseSnapshot_InvalidHoleFactors_ReturnsNull()
    {
        const string corrupt = "{\"ProfileKey\":\"Amend3a\",\"StandardVoltage\":220,\"KShutH\":1,\"KOpenQ\":1,\"KOpenPow\":1,\"KOpenCur\":1,\"KP2\":1,\"KEta\":1,\"KRpm\":1,\"HoleFactorsJson\":\"not json\"}";
        Assert.Null(CalibrationViewModel.TryParseSnapshot(corrupt));
    }

    [Theory]
    [InlineData(null!)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("not json at all")]
    [InlineData("{\"ProfileKey\":\"Amend3a\"}")]  // 缺 StandardVoltage：不能当可用快照
    public Task TryParseSnapshot_RejectsUnusableInput(string? json)
    {
        Assert.Null(CalibrationViewModel.TryParseSnapshot(json));
        return Task.CompletedTask;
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
