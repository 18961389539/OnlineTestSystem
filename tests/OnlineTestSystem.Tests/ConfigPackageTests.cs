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

            var cal = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == "Amend3a");
            cal.KP2 = 9.9;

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

            var cal = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == "Amend3a");
            Assert.Equal(1.06, cal.KP2, 3);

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
            var cal = await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == "Amend3a");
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
            Assert.Equal(2.5, (await db.CalibrationProfiles.FirstAsync(x => x.ProfileKey == "Amend3a")).KP2, 3);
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
            RotateVol = 0,
            QTime = 0
        };
        var badPackage = new ConfigPackage
        {
            Models = new List<VacuumModelSetting> { badModel },
            Calibrations = new List<CalibrationProfile>()
        };
        var issues = ConfigPackageService.Validate(badPackage);
        Assert.Contains(issues, x => x.Code == "CfgErrModelLimits");
        Assert.Contains(issues, x => x.Code == "CfgErrModelHoles");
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
    public async Task Import_V1Package_BackfillsLegacyGlobalSettingsIntoEveryModel()
    {
        // v1 包的测试口径只存在 Settings 上（旧版本就是这么导出的）。
        // 导入到 v2 库时必须整包共用一份灌进每个机型，否则机型会退化成实体默认值
        // ——例如 DC 阈值 0 会让串联系数整段失效，属于静默错数据。
        var package = await _service.BuildAsync("0.9.0");
        package.SchemaVersion = 1;
        foreach (var model in package.Models)
        {
            // 机型侧先摆成实体默认值，与即将灌入的旧口径全部相反
            model.EnableOpenTest = true;
            model.EnableEta1Test = false;
            model.LegacyDivideMaxHBy3 = true;
            model.DcVoltageThreshold = 60;
            model.DcSeriesMultiplier = 2;
            model.UseBarcode = false;
            model.LabelWidthMm = 60;
            model.LabelHeightMm = 40;
            model.AutoPrintLabel = false;
            model.CalibrationProfileKey = string.Empty;
        }

        package.Settings.EnableOpenTest = false;
        package.Settings.EnableEta1Test = true;
        package.Settings.LegacyDivideMaxHBy3 = false;
        package.Settings.DcVoltageThreshold = 48;
        package.Settings.DcSeriesMultiplier = 3;
        package.Settings.UseBarcode = true;
        package.Settings.LabelWidthMm = 80;
        package.Settings.LabelHeightMm = 50;
        package.Settings.AutoPrintLabel = true;

        string path = Path.Combine(_tempDir, "v1.otspkg");
        await ConfigPackageService.WriteAsync(package, path);
        var read = await ConfigPackageService.ReadAsync(path);

        Assert.Equal(1, read.SchemaVersion);
        // 读取阶段（Normalize）就应完成回灌，预览/校验看到的也是回灌后的值
        Assert.All(read.Models, m =>
        {
            Assert.False(m.EnableOpenTest);
            Assert.True(m.EnableEta1Test);
            Assert.False(m.LegacyDivideMaxHBy3);
            Assert.Equal(48, m.DcVoltageThreshold, 3);
            Assert.Equal(3, m.DcSeriesMultiplier, 3);
            Assert.True(m.UseBarcode);
            Assert.Equal(80, m.LabelWidthMm, 3);
            Assert.Equal(50, m.LabelHeightMm, 3);
            Assert.True(m.AutoPrintLabel);
        });

        var names = read.Models.Select(x => x.ModelName).ToList();
        await _service.ImportAsync(read, ConfigImportScope.Models, Path.Combine(_tempDir, "backup"), "1.0.0");

        await using var db = _factory.CreateDbContext();
        foreach (string name in names)
        {
            var stored = await db.VacuumSettings.FirstAsync(x => x.ModelName == name);
            Assert.False(stored.EnableOpenTest);
            Assert.True(stored.EnableEta1Test);
            Assert.False(stored.LegacyDivideMaxHBy3);
            Assert.Equal(48, stored.DcVoltageThreshold, 3);
            Assert.Equal(3, stored.DcSeriesMultiplier, 3);
            Assert.True(stored.UseBarcode);
            Assert.Equal(80, stored.LabelWidthMm, 3);
            Assert.Equal(50, stored.LabelHeightMm, 3);
            Assert.True(stored.AutoPrintLabel);
        }
    }

    [Fact]
    public async Task Import_V2Package_KeepsPerModelTestSettings()
    {
        // v2 包以机型为准：Settings 里的同名字段只是「新建配方的默认值」，
        // 若导入时仍用它覆盖机型，等于把已经配方化的参数又拉回全局，改造就白做了。
        var package = await _service.BuildAsync("1.0.0");
        var source = package.Models.First(x => x.ModelName == "C3003-B2");
        source.DcVoltageThreshold = 45;
        source.DcSeriesMultiplier = 4;
        source.UseBarcode = true;
        source.LabelWidthMm = 70;
        source.LabelHeightMm = 45;
        source.EnableEta3Test = true;

        package.Settings.DcVoltageThreshold = 60;
        package.Settings.DcSeriesMultiplier = 2;
        package.Settings.UseBarcode = false;
        package.Settings.LabelWidthMm = 60;
        package.Settings.LabelHeightMm = 40;
        package.Settings.EnableEta3Test = false;

        string path = Path.Combine(_tempDir, "v2.otspkg");
        await ConfigPackageService.WriteAsync(package, path);
        var read = await ConfigPackageService.ReadAsync(path);
        Assert.Equal(ConfigPackageConstants.CurrentSchemaVersion, read.SchemaVersion);

        await _service.ImportAsync(read, ConfigImportScope.Models, Path.Combine(_tempDir, "backup"), "1.0.0");

        await using var db = _factory.CreateDbContext();
        var stored = await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B2");
        Assert.Equal(45, stored.DcVoltageThreshold, 3);
        Assert.Equal(4, stored.DcSeriesMultiplier, 3);
        Assert.True(stored.UseBarcode);
        Assert.Equal(70, stored.LabelWidthMm, 3);
        Assert.Equal(45, stored.LabelHeightMm, 3);
        Assert.True(stored.EnableEta3Test);
    }

    [Fact]
    public async Task Export_LegacySettingsFollowTheActiveRecipe()
    {
        // v1 遗留字段（测试口径/条码/标签规格）在包里必须反映「激活配方当前在用的值」，
        // 而不是全局默认值：全局列自 v2 起只是新建配方的默认值，导出时通常已经过期。
        await using (var db = _factory.CreateDbContext())
        {
            var runtime = await db.RuntimeSettings.FirstAsync();
            runtime.ActiveModelName = "C3003-B2";
            await db.SaveChangesAsync();

            var model = await db.VacuumSettings.FirstAsync(x => x.ModelName == "C3003-B2");
            model.EnableEta1Test = true;
            model.EnableVacTest = false;
            model.LegacyDivideMaxHBy3 = false;
            model.DcVoltageThreshold = 45;
            model.DcSeriesMultiplier = 4;
            model.UseBarcode = true;
            model.LabelWidthMm = 70;
            model.LabelHeightMm = 45;
            model.AutoPrintLabel = true;
            await db.SaveChangesAsync();
        }

        var package = await _service.BuildAsync("1.0.0");

        Assert.Equal("C3003-B2", package.Settings.ActiveModelName);
        Assert.True(package.Settings.EnableEta1Test);
        Assert.False(package.Settings.EnableVacTest);
        Assert.False(package.Settings.LegacyDivideMaxHBy3);
        Assert.Equal(45, package.Settings.DcVoltageThreshold, 3);
        Assert.Equal(4, package.Settings.DcSeriesMultiplier, 3);
        Assert.True(package.Settings.UseBarcode);
        Assert.Equal(70, package.Settings.LabelWidthMm, 3);
        Assert.Equal(45, package.Settings.LabelHeightMm, 3);
        Assert.True(package.Settings.AutoPrintLabel);

        // 导出是只读操作：不得把配方口径反写回全局默认值
        await using (var db = _factory.CreateDbContext())
        {
            var runtime = await db.RuntimeSettings.FirstAsync();
#pragma warning disable CS0618 // 合法用途：确认导出没有反冲全局默认值
            Assert.True(runtime.LegacyDivideMaxHBy3);
            Assert.Equal(60, runtime.DcVoltageThreshold, 3);
            Assert.Equal(60, runtime.LabelWidthMm, 3);
            Assert.False(runtime.EnableEta1Test);
#pragma warning restore CS0618
        }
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
