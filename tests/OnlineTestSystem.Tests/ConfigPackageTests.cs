using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public class ConfigPackageTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TestDbFactory _factory;
    private readonly ConfigPackageService _service;

    public ConfigPackageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ots_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_tempDir, "cfg.db")}")
            .Options;
        _factory = new TestDbFactory(options);

        using var db = _factory.CreateDbContext();
        DatabaseInitializer.InitializeAsync(db).GetAwaiter().GetResult();

        _service = new ConfigPackageService(_factory);
    }

    [Fact]
    public async Task Export_DoesNotLeakStationLocalIds()
    {
        var package = await _service.BuildAsync("1.0.0");

        Assert.Equal(ConfigPackageConstants.SchemaName, package.Schema);
        Assert.Equal(ConfigPackageConstants.CurrentSchemaVersion, package.SchemaVersion);
        Assert.NotEmpty(package.Models);
        Assert.NotEmpty(package.Calibrations);
        Assert.All(package.Models, m => Assert.Equal(0, m.Id));
        Assert.All(package.Calibrations, c => Assert.Equal(0, c.Id));
        Assert.Equal(Environment.MachineName, package.SourceMachine);

        string? output = Environment.GetEnvironmentVariable("OTS_CONFIG_OUT");
        if (!string.IsNullOrWhiteSpace(output))
            await _service.ExportAsync(output, "1.0.0", "sample package");
    }

    [Fact]
    public async Task ExportThenImport_RestoresModelsCalibrationAndRuntime()
    {
        string path = Path.Combine(_tempDir, "cfg.otspkg");
        await _service.ExportAsync(path, "1.0.0", "产线克隆");

        // 配置包应保持人类可读：中文不转义，便于现场比对与版本管理
        string json = await File.ReadAllTextAsync(path);
        Assert.Contains("产线克隆", json);
        Assert.Contains($"\"SchemaVersion\": {ConfigPackageConstants.CurrentSchemaVersion}", json);

        // 破坏当前配置：改限值、删机型、改标定、改运行设置
        await using (var db = _factory.CreateDbContext())
        {
            var b3 = await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B3");
            b3.QHi = 12345;

            var b2 = await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B2");
            db.VacuumSettings.Remove(b2);

            var cal = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
            cal.KP2 = 9.9;
            var calA = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == CalibrationProfile.BoxAProfileKey);
            calA.KP2 = 9.8;

            var runtime = await db.RuntimeSettings.FirstAsync();
            runtime.Com4I4D = "COM9";

            // 测试口径随配方：破坏机型上的开关，导入后应被配置包覆盖回来
            b3.EnableEta1Test = true;
            b3.UseBarcode = true;

            await db.SaveChangesAsync();
        }

        var package = await ConfigPackageService.ReadAsync(path);
        var result = await _service.ImportAsync(package, ConfigImportScope.All, Path.Combine(_tempDir, "backup"), "1.0.0");

        Assert.Equal(1, result.ModelsAdded);
        Assert.True(result.ModelsUpdated >= 1);
        Assert.True(File.Exists(result.BackupPath), "import must back up the previous configuration first");

        await using (var db = _factory.CreateDbContext())
        {
            var b3 = await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B3");
            Assert.Equal(100, b3.QHi);
            Assert.NotNull(await db.VacuumSettings.FirstOrDefaultAsync(x => x.ModelName == "C3003-B2"));

            var calB = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
            Assert.Equal(1.0, calB.KP2, 3);
            var calA = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == CalibrationProfile.BoxAProfileKey);
            Assert.Equal(1.0, calA.KP2, 3);

            var runtime = await db.RuntimeSettings.FirstAsync();
            Assert.Equal("COM1", runtime.Com4I4D);

            // v2：测试项开关 / 条码开关来自配方的机型级字段
            Assert.False(b3.EnableEta1Test);
            Assert.False(b3.UseBarcode);
        }
    }

    [Fact]
    public async Task Import_KeepsLocalOnlyModels()
    {
        string path = Path.Combine(_tempDir, "cfg.otspkg");
        await _service.ExportAsync(path, "1.0.0");

        var repo = new OnlineTestRepository(_factory);
        await repo.SaveOrUpdateModelAsync(new VacuumModelSetting
        {
            ModelName = "LOCAL-ONLY",
            QHi = 10,
            OpenPowerHi = 10,
            OpenCurHi = 10,
            P2Hi = 10,
            EfficHi = 10,
            VacuumHi = 10
        });

        var package = await ConfigPackageService.ReadAsync(path);
        await _service.ImportAsync(package, ConfigImportScope.All, Path.Combine(_tempDir, "backup"), "1.0.0");

        await using var db = _factory.CreateDbContext();
        Assert.NotNull(await db.VacuumSettings.FirstOrDefaultAsync(x => x.ModelName == "LOCAL-ONLY"));
    }

    [Fact]
    public async Task Import_ModelsScopeOnly_LeavesCalibrationAndRuntimeUntouched()
    {
        string path = Path.Combine(_tempDir, "cfg.otspkg");
        await _service.ExportAsync(path, "1.0.0");

        await using (var db = _factory.CreateDbContext())
        {
            var cal = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey);
            cal.KP2 = 2.5;
            // 用「未迁移」的工位级字段做探针：标签尺寸/测试项开关已是配方字段，
            // 用它们验证不了 Models 范围内的导入行为。
            var runtime = await db.RuntimeSettings.FirstAsync();
            runtime.Com4I4D = "COM9";
            runtime.LabelPrinterName = "Zebra-Probe";
            await db.SaveChangesAsync();
        }

        var package = await ConfigPackageService.ReadAsync(path);
        await _service.ImportAsync(package, ConfigImportScope.Models, Path.Combine(_tempDir, "backup"), "1.0.0");

        await using (var db = _factory.CreateDbContext())
        {
            Assert.Equal(2.5, (await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == CalibrationProfile.BoxBProfileKey)).KP2, 3);
            var runtime = await db.RuntimeSettings.FirstAsync();
            // 只导入 Models：工位级探针必须保持现场改过的值，而不是被包里的旧值覆盖
            Assert.Equal("COM9", runtime.Com4I4D);
            Assert.Equal("Zebra-Probe", runtime.LabelPrinterName);
        }
    }

    [Fact]
    public async Task Preview_ReportsNewAndUpdatedModels()
    {
        string path = Path.Combine(_tempDir, "cfg.otspkg");
        await _service.ExportAsync(path, "1.0.0");
        var package = await ConfigPackageService.ReadAsync(path);

        await using (var db = _factory.CreateDbContext())
        {
            db.VacuumSettings.Remove(await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B2"));
            await db.SaveChangesAsync();
        }

        var preview = await _service.PreviewAsync(package, "1.0.0");

        Assert.Contains("C3003-B2", preview.NewModels);
        Assert.Contains("C3003-B3", preview.UpdatedModels);
        Assert.Equal(2, preview.TotalModelCount);
        Assert.Equal(2, preview.CalibrationCount);
    }

    [Fact]
    public void Validate_RejectsWrongSchemaVersionAndRanges()
    {
        var wrongSchema = ConfigPackageService.Validate(new ConfigPackage { Schema = "Other.App" });
        Assert.Contains(wrongSchema, x => x.Code == "CfgErrSchema");

        var wrongVersion = ConfigPackageService.Validate(new ConfigPackage { SchemaVersion = 99 });
        Assert.Contains(wrongVersion, x => x.Code == "CfgErrVersion");

        var badModel = new VacuumModelSetting
        {
            ModelName = "BAD",
            QLo = 100,
            QHi = 1,
            PHosize = 0,
            OpenHosize = 0,
            OrificePlateThicknessMm = 0,
            RotateVol = 0,
            QTime = 0
        };
        var badPackage = new ConfigPackage
        {
            Models = new List<VacuumModelSetting> { badModel },
            Calibrations = new List<CalibrationProfile>(),
            // 旧版口径：试验电压在全局设置里校验，模型级 RotateVol 不再作为导入拦截条件。
            Settings = new ConfigSettings { TestVoltage = 0 }
        };
        var issues = ConfigPackageService.Validate(badPackage);
        Assert.Contains(issues, x => x.Code == "CfgErrModelLimits");
        Assert.Contains(issues, x => x.Code == "CfgErrModelHoles");
        Assert.Contains(issues, x => x.Code == "CfgErrModelOrificeThickness");
        Assert.Contains(issues, x => x.Code == "CfgErrModelVoltage");
        Assert.Contains(issues, x => x.Code == "CfgErrModelTimes");
    }

    [Fact]
    public void Validate_ChecksEta23ParametersOnlyWhenEnabled()
    {
        var model = new VacuumModelSetting
        {
            ModelName = "OPTIONAL-ETA",
            EnableEta2Test = false,
            EnableEta3Test = false,
            EtaTime2 = 0,
            EtaTime3 = 0,
            PHosize2 = 0,
            PHosize3 = 0
        };
        var package = new ConfigPackage
        {
            Models = new List<VacuumModelSetting> { model },
            Calibrations = new List<CalibrationProfile>()
        };

        var disabledIssues = ConfigPackageService.Validate(package);
        Assert.DoesNotContain(disabledIssues, x => x.Code == "CfgErrModelTimes");
        Assert.DoesNotContain(disabledIssues, x => x.Code == "CfgErrModelHoles");

        model.EnableEta2Test = true;
        var enabledIssues = ConfigPackageService.Validate(package);
        Assert.Contains(enabledIssues, x => x.Code == "CfgErrModelTimes");
        Assert.Contains(enabledIssues, x => x.Code == "CfgErrModelHoles");
    }

    [Fact]
    public async Task Read_RejectsBrokenJson()
    {
        string path = Path.Combine(_tempDir, "broken.otspkg");
        await File.WriteAllTextAsync(path, "{ not a package");

        await Assert.ThrowsAsync<ConfigPackageException>(() => ConfigPackageService.ReadAsync(path));
    }

    [Fact]
    public async Task Import_RejectsOlderSchemaVersion()
    {
        var package = await _service.BuildAsync("1.0.0");
        package.SchemaVersion = ConfigPackageConstants.CurrentSchemaVersion - 1;

        string path = Path.Combine(_tempDir, "old.otspkg");
        await ConfigPackageService.WriteAsync(package, path);
        var read = await ConfigPackageService.ReadAsync(path);

        var issues = ConfigPackageService.Validate(read);
        Assert.Contains(issues, x => x.Code == "CfgErrVersion");
        await Assert.ThrowsAsync<ConfigPackageException>(() =>
            _service.ImportAsync(read, ConfigImportScope.Models, Path.Combine(_tempDir, "backup"), "1.0.0"));
    }

    [Fact]
    public async Task Import_KeepsPerModelTestSettings()
    {
        var package = await _service.BuildAsync("1.0.0");
        var source = package.Models.First(x => x.ModelName == "C3003-B2");
        source.UseBarcode = true;
        source.LabelWidthMm = 70;
        source.LabelHeightMm = 45;
        source.EnableEta3Test = true;

        string path = Path.Combine(_tempDir, "current.otspkg");
        await ConfigPackageService.WriteAsync(package, path);
        var read = await ConfigPackageService.ReadAsync(path);
        Assert.Equal(ConfigPackageConstants.CurrentSchemaVersion, read.SchemaVersion);

        await _service.ImportAsync(read, ConfigImportScope.Models, Path.Combine(_tempDir, "backup"), "1.0.0");

        await using var db = _factory.CreateDbContext();
        var stored = await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B2");
        Assert.True(stored.UseBarcode);
        Assert.Equal(70, stored.LabelWidthMm, 3);
        Assert.Equal(45, stored.LabelHeightMm, 3);
        Assert.True(stored.EnableEta3Test);
    }

    [Fact]
    public async Task Import_LegacyCom871XCKey_MapsToComZWD415()
    {
        var package = await _service.BuildAsync("1.0.0");
        string path = Path.Combine(_tempDir, "legacy.otspkg");
        await ConfigPackageService.WriteAsync(package, path);

        // 模拟 871XC 时代的旧配置包：只有旧字段名，且端口值与默认值不同
        string legacyJson = (await File.ReadAllTextAsync(path))
            .Replace("\"ComZWD415\": \"COM2\"", "\"Com871XC\": \"COM7\"");
        await File.WriteAllTextAsync(path, legacyJson);

        var read = await ConfigPackageService.ReadAsync(path);
        Assert.Equal("COM7", read.Settings.Com871XC);
        await _service.ImportAsync(read, ConfigImportScope.Runtime, Path.Combine(_tempDir, "backup"), "1.0.0");

        await using (var db = _factory.CreateDbContext())
        {
            var runtime = await db.RuntimeSettings.FirstAsync();
            Assert.Equal("COM7", runtime.ComZWD415);
        }

        // 新导出只写新键，不再带旧别名
        string exported = Path.Combine(_tempDir, "current.otspkg");
        await _service.ExportAsync(exported, "1.0.0");
        string exportedJson = await File.ReadAllTextAsync(exported);
        Assert.Contains("\"ComZWD415\":", exportedJson);
        Assert.DoesNotContain("\"Com871XC\":", exportedJson);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class TestDbFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}
