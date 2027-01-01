using System.IO;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 标定核查与标定分开：核查只算偏差、写审计、不改系数；标定保存后旧核查自动过期。
/// </summary>
[Collection(WpfCollection.Name)]
public class CalibrationVerificationViewModelTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_calverify_{Guid.NewGuid():N}");
    private int _dbIndex;

    private (CalibrationViewModel Vm, OnlineTestRepository Repo, AuditService Audit) BuildViewModel(
        bool withAuditLogger = true, string? sharedDbPath = null)
    {
        Directory.CreateDirectory(_tempDir);
        string dbPath = sharedDbPath ?? Path.Combine(_tempDir, $"calverify_{_dbIndex++}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        var repo = new OnlineTestRepository(factory);
        var auditService = new AuditService(factory);
        var auditLogger = withAuditLogger ? new AuditLogger(auditService) : null;
        return (new CalibrationViewModel(repo, auditLogger, auditService), repo, auditService);
    }

    private static void FillVerification(
        CalibrationViewModel vm, string itemKey, string reference, string measured,
        string tolerance = "5", string standardDevice = "")
    {
        vm.SelectedVerificationItem = vm.VerificationItems.Single(x => x.Key == itemKey);
        vm.VerifyReferenceText = reference;
        vm.VerifyMeasuredText = measured;
        vm.VerifyToleranceText = tolerance;
        vm.VerifyStandardDeviceText = standardDevice;
    }

    [Fact]
    public Task VerificationPass_RecordsAuditAndLeavesCalibrationUntouched() => _ui.RunAsync(async () =>
    {
        var (vm, repo, audit) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        var (beforeB, beforeA) = await repo.GetCalibrationProfilesAsync();
        string beforeVersion = CalibrationProfileResolver.BuildVersion(beforeB);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "102", "5", "STD-001");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        Assert.True(vm.LatestVerificationPassed);
        Assert.False(vm.LatestVerificationStale);
        Assert.False(string.IsNullOrWhiteSpace(vm.LatestVerificationText));
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
        Assert.Equal(OperationStatusKind.Success, vm.StatusKind);
        Assert.False(vm.HasVerifyInputError);
        Assert.Equal(string.Empty, vm.VerifyInputError);

        // 核查不修改标定档，也不需要保存标定
        var (afterB, afterA) = await repo.GetCalibrationProfilesAsync();
        Assert.Equal(beforeB.KOpenQ, afterB.KOpenQ);
        Assert.Equal(beforeB.HoleFactorsJson, afterB.HoleFactorsJson);
        Assert.Equal(beforeA.HoleFactorsJson, afterA.HoleFactorsJson);
        Assert.Equal(beforeVersion, CalibrationProfileResolver.BuildVersion(afterB));

        var entries = await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification));
        var entry = Assert.Single(entries);
        Assert.Equal("BoxB", entry.Target);
        Assert.Null(entry.BeforeJson); // 只记录 after，不算标定变更
        Assert.NotNull(entry.AfterJson);

        var record = CalibrationViewModel.TryParseVerificationRecord(entry.AfterJson);
        Assert.NotNull(record);
        Assert.Equal(CalibrationVerificationItems.Vacuum, record!.ItemKey);
        Assert.Equal("kPa", record.Unit);
        Assert.Equal(100, record.ReferenceValue, 6);
        Assert.Equal(102, record.MeasuredValue, 6);
        Assert.Equal(2, record.DeviationPct, 6);
        Assert.Equal(5, record.TolerancePct, 6);
        Assert.True(record.Passed);
        Assert.Equal("STD-001", record.StandardDevice);
        Assert.Equal(beforeVersion, record.CalibrationVersion);
        Assert.False(string.IsNullOrWhiteSpace(vm.VerificationStateText));
    });

    [Fact]
    public Task VerificationFail_IsRecordedWithOutOfToleranceState() => _ui.RunAsync(async () =>
    {
        var (vm, repo, audit) = BuildViewModel();
        await vm.LoadAsync(220, 220);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "90", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        Assert.False(vm.LatestVerificationPassed);
        Assert.False(vm.LatestVerificationStale);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
        Assert.Equal(OperationStatusKind.Error, vm.StatusKind); // 超差不能再显示成功绿

        var entry = Assert.Single(await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification)));
        var record = CalibrationViewModel.TryParseVerificationRecord(entry.AfterJson);
        Assert.NotNull(record);
        Assert.False(record!.Passed);
        Assert.Equal(10, record.DeviationPct, 6);

        // 超差只记录并提示，不自动改系数
        var (afterB, _) = await repo.GetCalibrationProfilesAsync();
        Assert.Equal(1.0, afterB.KOpenQ, 6);
    });

    [Fact]
    public Task SavingCalibration_MarksPreviousVerificationStale() => _ui.RunAsync(async () =>
    {
        var (vm, _, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        FillVerification(vm, CalibrationVerificationItems.Flow, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);
        Assert.True(vm.LatestVerificationPassed);
        Assert.False(vm.LatestVerificationStale);

        // 小改动（+5%）一次确认即可保存
        vm.KOpenQ = 1.05;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);

        Assert.True(vm.LatestVerificationPassed);
        Assert.True(vm.LatestVerificationStale);
        Assert.False(string.IsNullOrWhiteSpace(vm.VerificationStateText));
    });

    [Fact]
    public Task VerificationHistory_PersistsAcrossReloadFromAudit() => _ui.RunAsync(async () =>
    {
        string dbPath = Path.Combine(_tempDir, $"shared_{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(_tempDir);
        var (first, _, _) = BuildViewModel(sharedDbPath: dbPath);
        await first.LoadAsync(220, 220);
        FillVerification(first, CalibrationVerificationItems.OpenPower, "500", "502.5", "1");
        await first.RecordVerificationCommand.ExecuteAsync(null);
        Assert.True(first.LatestVerificationPassed); // 偏差 0.5% <= 1%
        Assert.False(first.LatestVerificationStale);

        var (reloaded, _, _) = BuildViewModel(sharedDbPath: dbPath);
        await reloaded.LoadAsync(220, 220);
        Assert.True(reloaded.LatestVerificationPassed);
        Assert.False(reloaded.LatestVerificationStale);
        Assert.False(string.IsNullOrWhiteSpace(reloaded.LatestVerificationText));
    });

    [Fact]
    public Task InvalidVerificationInput_IsNotRecorded() => _ui.RunAsync(async () =>
    {
        var (vm, _, audit) = BuildViewModel();
        await vm.LoadAsync(220, 220);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "0", "100", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        Assert.Null(vm.LatestVerificationPassed);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
        // 行内错误：就近显示，不再只靠页面底部状态
        Assert.True(vm.HasVerifyInputError);
        Assert.False(string.IsNullOrWhiteSpace(vm.VerifyInputError));
        Assert.Empty(await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification)));

        // 修改输入后旧错误立即清除
        vm.VerifyReferenceText = "100";
        Assert.False(vm.HasVerifyInputError);
        Assert.Equal(string.Empty, vm.VerifyInputError);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "100", "101");
        await vm.RecordVerificationCommand.ExecuteAsync(null);
        Assert.Null(vm.LatestVerificationPassed);
        Assert.True(vm.HasVerifyInputError);
        Assert.Empty(await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification)));
    });

    [Fact]
    public Task MissingAuditLogger_ReportsUnavailableInsteadOfSilentPass() => _ui.RunAsync(async () =>
    {
        var (vm, _, _) = BuildViewModel(withAuditLogger: false);
        await vm.LoadAsync(220, 220);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        Assert.Null(vm.LatestVerificationPassed);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    });

    [Fact]
    public Task VerificationStatus_KeepsLatestPerItem_FailureNotOverwrittenByLaterPass() => _ui.RunAsync(async () =>
    {
        string dbPath = Path.Combine(_tempDir, $"peritem_{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(_tempDir);
        var (vm, _, audit) = BuildViewModel(sharedDbPath: dbPath);
        await vm.LoadAsync(220, 220);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "90", "5"); // 超差
        await vm.RecordVerificationCommand.ExecuteAsync(null);
        FillVerification(vm, CalibrationVerificationItems.Flow, "100", "101", "5"); // 通过
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        // 后一次风量通过不能把真空度的失败覆盖掉
        Assert.False(vm.LatestVerificationPassed);
        Assert.False(vm.LatestVerificationStale);
        Assert.True(vm.HasVerificationRecords);
        Assert.Equal(4, vm.VerificationItemStates.Count);
        Assert.False(vm.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.Vacuum).Passed);
        Assert.True(vm.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.Flow).Passed);
        var power = vm.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.OpenPower);
        Assert.Null(power.Passed);
        Assert.Equal(Loc.T("CalVerifyStateNone", "Not verified"), power.StateText);
        Assert.Equal(2, (await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification))).Count);

        // 重新载入后按项恢复，而不是只剩最后一条
        var (reloaded, _, _) = BuildViewModel(sharedDbPath: dbPath);
        await reloaded.LoadAsync(220, 220);
        Assert.False(reloaded.LatestVerificationPassed);
        Assert.False(reloaded.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.Vacuum).Passed);
        Assert.True(reloaded.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.Flow).Passed);
        Assert.Null(reloaded.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.OpenPower).Passed);
    });

    [Fact]
    public Task ReVerifyingOneItem_LeavesOtherItemsStale() => _ui.RunAsync(async () =>
    {
        var (vm, _, _) = BuildViewModel();
        await vm.LoadAsync(220, 220);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);
        FillVerification(vm, CalibrationVerificationItems.Flow, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        // 小改动（+5%）一次确认即可保存，两套旧核查都过期
        vm.KOpenQ = 1.05;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);
        Assert.True(vm.LatestVerificationStale);

        // 只重新核查真空度：真空度恢复有效，风量仍为过期
        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        Assert.True(vm.LatestVerificationStale);
        Assert.False(vm.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.Vacuum).Stale);
        Assert.True(vm.VerificationItemStates.Single(x => x.ItemKey == CalibrationVerificationItems.Flow).Stale);
    });

    [Fact]
    public Task UnsavedCalibrationChanges_BlockVerificationAndRecordNothing() => _ui.RunAsync(async () =>
    {
        var (vm, _, audit) = BuildViewModel();
        await vm.LoadAsync(220, 220);
        Assert.False(vm.HasUnsavedChanges);

        vm.KOpenQ = 1.05; // 未保存的表单修改
        Assert.True(vm.HasUnsavedChanges);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);

        Assert.Null(vm.LatestVerificationPassed);
        Assert.Equal(OperationStatusKind.Warning, vm.StatusKind);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
        Assert.Empty(await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification)));

        // 保存标定后表单干净，核查才允许记录，并挂在新的标定版本上
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(vm.LastSaveSucceeded, vm.StatusMessage);
        Assert.False(vm.HasUnsavedChanges);

        FillVerification(vm, CalibrationVerificationItems.Vacuum, "100", "101", "5");
        await vm.RecordVerificationCommand.ExecuteAsync(null);
        Assert.True(vm.LatestVerificationPassed);
        Assert.Equal(OperationStatusKind.Success, vm.StatusKind);
        Assert.Single(await audit.QueryAsync(new AuditQuery(Action: AuditActions.CalibrationVerification)));
    });

    [Fact]
    public Task VerificationUnit_FollowsSelectedBox() => _ui.RunAsync(async () =>
    {
        var (vm, _, _) = BuildViewModel();
        await vm.LoadAsync(220, 220, TestBox.B);
        vm.SelectedVerificationItem = vm.VerificationItems.Single(x => x.Key == CalibrationVerificationItems.Vacuum);
        Assert.Equal("kPa", vm.VerifyUnitText);
        vm.SelectedVerificationItem = vm.VerificationItems.Single(x => x.Key == CalibrationVerificationItems.Flow);
        Assert.Equal("L/s", vm.VerifyUnitText);

        await vm.LoadAsync(220, 220, TestBox.A);
        vm.SelectedVerificationItem = vm.VerificationItems.Single(x => x.Key == CalibrationVerificationItems.Vacuum);
        Assert.Equal("inH2O", vm.VerifyUnitText);
        vm.SelectedVerificationItem = vm.VerificationItems.Single(x => x.Key == CalibrationVerificationItems.Flow);
        Assert.Equal("CFM", vm.VerifyUnitText);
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
