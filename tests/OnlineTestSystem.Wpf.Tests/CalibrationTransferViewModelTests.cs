using System.IO;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 标准样机比对（多项目比对并留痕）与设备间标定传递（.otscal 导出/导入）。
/// </summary>
[Collection(WpfCollection.Name)]
public class CalibrationTransferViewModelTests(WpfDispatcherFixture ui) : IDisposable
{
    private readonly WpfDispatcherFixture _ui = ui;
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_caltransfer_{Guid.NewGuid():N}");
    private int _dbIndex;

    private sealed record Station(
        string DbPath,
        TestDbFactory Factory,
        OnlineTestRepository Repo,
        AuditService AuditService,
        AuditLogger AuditLogger)
    {
        public CalibrationViewModel CreateVm() => new(Repo, AuditLogger, AuditService);
    }

    private Station CreateStation()
    {
        Directory.CreateDirectory(_tempDir);
        string dbPath = Path.Combine(_tempDir, $"station_{_dbIndex++}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        var factory = new TestDbFactory(options);
        using (var db = factory.CreateDbContext())
            DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        var repo = new OnlineTestRepository(factory);
        var auditService = new AuditService(factory);
        return new Station(dbPath, factory, repo, auditService, new AuditLogger(auditService));
    }

    private static void SetTargetCertificate(Station station, string certificateNo)
    {
        using var db = station.Factory.CreateDbContext();
        var profile = db.CalibrationProfiles.Single(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
        profile.CertificateNo = certificateNo;
        db.SaveChanges();
    }

    private static SampleComparisonRowViewModel Row(CalibrationViewModel vm, string itemKey)
        => vm.SampleComparisonRows.Single(x => x.ItemKey == itemKey);

    [Fact]
    public Task SampleComparison_Pass_RecordsAuditWithoutChangingCalibration() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220);
        var (beforeB, _) = await station.Repo.GetCalibrationProfilesAsync();
        string beforeVersion = CalibrationProfileResolver.BuildVersion(beforeB);

        vm.SampleIdText = "GOLD-001";
        vm.SampleSourceStationText = "LINE1-ST2";
        vm.SampleToleranceText = "5";
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "102";
        Row(vm, CalibrationVerificationItems.Flow).ReferenceText = "50";
        Row(vm, CalibrationVerificationItems.Flow).MeasuredText = "48";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);

        Assert.True(vm.SampleComparisonPassed);
        Assert.False(string.IsNullOrWhiteSpace(vm.SampleComparisonSummary));
        Assert.False(string.IsNullOrWhiteSpace(Row(vm, CalibrationVerificationItems.Vacuum).ResultText));
        Assert.Equal(string.Empty, Row(vm, CalibrationVerificationItems.OpenPower).ResultText);

        var (afterB, _) = await station.Repo.GetCalibrationProfilesAsync();
        Assert.Equal(beforeVersion, CalibrationProfileResolver.BuildVersion(afterB));

        var entry = Assert.Single(await station.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.StandardSampleComparison)));
        Assert.Equal("BoxB", entry.Target);
        var record = JsonSerializer.Deserialize<StandardSampleComparisonRecord>(
            entry.AfterJson!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(record);
        Assert.Equal("GOLD-001", record!.SampleId);
        Assert.Equal("LINE1-ST2", record.SourceStation);
        Assert.Equal(5, record.TolerancePct, 6);
        Assert.Equal(2, record.Rows.Count);
        Assert.True(record.Passed);
        Assert.Equal(2, record.Rows.Single(x => x.ItemKey == CalibrationVerificationItems.Vacuum).DeviationPct, 6);
        Assert.Equal(beforeVersion, record.CalibrationVersion);
    });

    [Fact]
    public Task SampleComparison_FailWhenAnyItemExceedsTolerance() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220);

        vm.SampleIdText = "GOLD-002";
        vm.SampleToleranceText = "5";
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "90";
        Row(vm, CalibrationVerificationItems.OpenPower).ReferenceText = "500";
        Row(vm, CalibrationVerificationItems.OpenPower).MeasuredText = "505";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);

        Assert.False(vm.SampleComparisonPassed);
        var entry = Assert.Single(await station.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.StandardSampleComparison)));
        var record = JsonSerializer.Deserialize<StandardSampleComparisonRecord>(
            entry.AfterJson!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(record);
        Assert.False(record!.Passed);
        Assert.Single(record.Rows, x => !x.Passed);
        Assert.Equal(10, record.Rows.Single(x => x.ItemKey == CalibrationVerificationItems.Vacuum).DeviationPct, 6);
    });

    [Fact]
    public Task SampleComparison_InvalidOrIncompleteInput_IsNotRecorded() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220);

        // 缺样机编号
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "100";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.Null(vm.SampleComparisonPassed);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));

        // 缺至少一个完整项目
        vm.SampleIdText = "GOLD-003";
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.Null(vm.SampleComparisonPassed);

        // 只有参考值、没有实测值
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "100";
        Row(vm, CalibrationVerificationItems.Flow).ReferenceText = "50";
        Row(vm, CalibrationVerificationItems.Flow).MeasuredText = "";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.Null(vm.SampleComparisonPassed);

        Assert.Empty(await station.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.StandardSampleComparison)));
    });

    [Fact]
    public Task SampleComparison_EditingInputInvalidatesPreviousResult() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220);
        vm.SampleIdText = "GOLD-005";
        var row = Row(vm, CalibrationVerificationItems.Vacuum);
        row.ReferenceText = "100";
        row.MeasuredText = "102";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.True(vm.SampleComparisonPassed);
        Assert.True(row.Passed);
        Assert.NotEqual(string.Empty, row.ResultText);
        Assert.NotEqual(string.Empty, vm.SampleComparisonSummary);
        Assert.Equal(OperationStatusKind.Success, vm.StatusKind);

        // 改了实测值：旧结论立即作废，不能继续显示“通过”
        row.MeasuredText = "90";
        Assert.Null(row.Passed);
        Assert.Equal(string.Empty, row.ResultText);
        Assert.Null(vm.SampleComparisonPassed);
        Assert.Equal(string.Empty, vm.SampleComparisonSummary);
    });

    [Fact]
    public Task SampleComparison_UnsavedCalibrationChanges_AreBlocked() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220);
        vm.KOpenPow = 1.05; // 未保存的表单修改
        vm.SampleIdText = "GOLD-004";
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "101";

        await vm.CompareStandardSampleCommand.ExecuteAsync(null);

        Assert.Null(vm.SampleComparisonPassed);
        Assert.Equal(OperationStatusKind.Warning, vm.StatusKind);
        Assert.Empty(await station.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.StandardSampleComparison)));
    });

    [Fact]
    public Task SampleComparison_InlineErrors_NameTheRowOrFieldAndClearOnEdit() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220);

        // 缺样机编号：顶部字段行内错误
        Row(vm, CalibrationVerificationItems.Vacuum).ReferenceText = "100";
        Row(vm, CalibrationVerificationItems.Vacuum).MeasuredText = "102";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.True(vm.HasSampleComparisonInputError);
        Assert.False(string.IsNullOrWhiteSpace(vm.SampleComparisonInputError));
        Assert.Null(vm.SampleComparisonPassed);

        // 改了编号后旧错误清除
        vm.SampleIdText = "GOLD-007";
        Assert.False(vm.HasSampleComparisonInputError);
        Assert.Equal(string.Empty, vm.SampleComparisonInputError);

        // 某一行实测值非法：错误落在该行上，其他行不背锅
        var flow = Row(vm, CalibrationVerificationItems.Flow);
        flow.ReferenceText = "50";
        flow.MeasuredText = "-1";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.True(flow.HasError);
        Assert.False(string.IsNullOrWhiteSpace(flow.ErrorText));
        Assert.Contains(flow.Label, flow.ErrorText, StringComparison.Ordinal);
        Assert.False(Row(vm, CalibrationVerificationItems.Vacuum).HasError);
        Assert.Null(vm.SampleComparisonPassed);

        // 修正后错误清除，正常记录
        flow.MeasuredText = "49";
        Assert.False(flow.HasError);
        Assert.Equal(string.Empty, flow.ErrorText);
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.True(vm.SampleComparisonPassed);
        Assert.False(flow.HasError);
        Assert.False(vm.HasSampleComparisonInputError);
    });

    [Fact]
    public Task SwitchingBox_ClearsUnitBoundVerificationAndComparisonInputs() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220, TestBox.B);

        vm.VerifyReferenceText = "100";
        vm.VerifyMeasuredText = "102";
        vm.VerifyStandardDeviceText = "STD-1";
        vm.SampleIdText = "GOLD-006";
        var vacuum = Row(vm, CalibrationVerificationItems.Vacuum);
        vacuum.ReferenceText = "100";
        vacuum.MeasuredText = "102";
        await vm.CompareStandardSampleCommand.ExecuteAsync(null);
        Assert.True(vm.SampleComparisonPassed);

        vm.ConfirmHandler = (_, _) => true;
        vm.IsBoxA = true;

        Assert.True(vm.IsBoxA);
        // 单位变化（kPa→inH2O、L/s→CFM）：旧输入与旧结果必须清空，样机编号保留
        Assert.Equal(string.Empty, vm.VerifyReferenceText);
        Assert.Equal(string.Empty, vm.VerifyMeasuredText);
        Assert.Equal(string.Empty, vm.VerifyStandardDeviceText);
        Assert.Equal("inH2O", vacuum.Unit);
        Assert.Equal(string.Empty, vacuum.ReferenceText);
        Assert.Equal(string.Empty, vacuum.MeasuredText);
        Assert.Equal(string.Empty, vacuum.ResultText);
        Assert.Null(vacuum.Passed);
        Assert.Null(vm.SampleComparisonPassed);
        Assert.Equal(string.Empty, vm.SampleComparisonSummary);
        Assert.Equal("GOLD-006", vm.SampleIdText);
    });

    [Fact]
    public Task SampleComparison_UnitsFollowBox() => _ui.RunAsync(async () =>
    {
        var station = CreateStation();
        var vm = station.CreateVm();
        await vm.LoadAsync(220, 220, TestBox.A);
        Assert.Equal("inH2O", Row(vm, CalibrationVerificationItems.Vacuum).Unit);
        Assert.Equal("CFM", Row(vm, CalibrationVerificationItems.Flow).Unit);

        await vm.LoadAsync(220, 220, TestBox.B);
        Assert.Equal("kPa", Row(vm, CalibrationVerificationItems.Vacuum).Unit);
        Assert.Equal("L/s", Row(vm, CalibrationVerificationItems.Flow).Unit);
    });

    [Fact]
    public Task ExportImport_TransfersCoefficientsAndRequiresReverification() => _ui.RunAsync(async () =>
    {
        // 源工位：先保存一份已调整系数
        var source = CreateStation();
        var sourceVm = source.CreateVm();
        await sourceVm.LoadAsync(220, 220);
        sourceVm.KOpenQ = 1.05; // +5% 小改动，一次确认保存
        await sourceVm.ConfirmCommand.ExecuteAsync(null);
        Assert.True(sourceVm.LastSaveSucceeded, sourceVm.StatusMessage);

        string path = Path.Combine(_tempDir, "transfer.otscal");
        Assert.True(await sourceVm.ExportCalibrationTransferAsync(path, "test-version"));
        Assert.True(File.Exists(path));
        Assert.Single(await source.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.ExportCalibrationTransfer)));

        var package = await CalibrationTransfer.ReadAsync(path);
        Assert.Empty(CalibrationTransfer.Validate(package));
        Assert.Equal(2, package.Profiles.Count);

        // 目标工位：保留本机证书；先做一次核查通过，再导入
        var target = CreateStation();
        SetTargetCertificate(target, "LOCAL-CERT");
        var targetVm = target.CreateVm();
        await targetVm.LoadAsync(220, 220);
        targetVm.SelectedVerificationItem = targetVm.VerificationItems.Single(
            x => x.Key == CalibrationVerificationItems.Vacuum);
        targetVm.VerifyReferenceText = "100";
        targetVm.VerifyMeasuredText = "100";
        targetVm.VerifyToleranceText = "5";
        await targetVm.RecordVerificationCommand.ExecuteAsync(null);
        Assert.True(targetVm.LatestVerificationPassed);
        Assert.False(targetVm.LatestVerificationStale);

        Assert.True(await targetVm.ImportCalibrationTransferAsync(package));

        var (targetB, _) = await target.Repo.GetCalibrationProfilesAsync();
        Assert.Equal(1.05, targetB.KOpenQ, 6);
        Assert.Equal(1.05, targetVm.KOpenQ, 6);
        Assert.Equal("LOCAL-CERT", targetB.CertificateNo); // 本机证书不被传递包覆盖
        Assert.True(targetVm.LatestVerificationStale);     // 导入改变了系数版本，旧核查过期

        var importEntry = Assert.Single(await target.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.ImportCalibrationTransfer)));
        Assert.Contains("BoxB", importEntry.Target, StringComparison.Ordinal);
        Assert.Contains("BoxA", importEntry.Target, StringComparison.Ordinal);
        Assert.NotNull(importEntry.AfterJson);
    });

    [Fact]
    public Task Import_TamperedPackage_IsRejectedAndTargetUnchanged() => _ui.RunAsync(async () =>
    {
        var target = CreateStation();
        var targetVm = target.CreateVm();
        await targetVm.LoadAsync(220, 220);
        var (beforeB, _) = await target.Repo.GetCalibrationProfilesAsync();

        var package = CalibrationTransfer.BuildPackage(
            "test-version", "SOURCE", new[] { beforeB });
        package.Profiles[0].KOpenQ = 1.5; // 改了内容但不重算校验和

        Assert.False(await targetVm.ImportCalibrationTransferAsync(package));

        var (afterB, _) = await target.Repo.GetCalibrationProfilesAsync();
        Assert.Equal(beforeB.KOpenQ, afterB.KOpenQ, 6);
        Assert.Equal(beforeB.HoleFactorsJson, afterB.HoleFactorsJson);
        Assert.False(string.IsNullOrWhiteSpace(targetVm.StatusMessage));
        Assert.Empty(await target.AuditService.QueryAsync(
            new AuditQuery(Action: AuditActions.ImportCalibrationTransfer)));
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
