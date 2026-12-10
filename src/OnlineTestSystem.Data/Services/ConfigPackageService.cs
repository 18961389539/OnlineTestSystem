using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public sealed class ConfigPackageException : Exception
{
    public ConfigPackageException(string message) : base(message) { }
    public ConfigPackageException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// 配置包的导出、校验、预览与导入。
/// 导入是「按名合并」：同名机型/标定档更新，本地独有的项保留不删，
/// 避免一次误导入把整条产线的机型表清空。
/// </summary>
public sealed class ConfigPackageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IDbContextFactory<AppDbContext> _factory;

    public ConfigPackageService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<ConfigPackage> BuildAsync(
        string appVersion,
        string? note = null,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);

        // 分步限值必须一起导出，否则配置包下发到别的工位会丢掉每一档的独立限值。
        var models = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        foreach (var model in models)
        {
            model.Id = 0;
            model.EnsureStepLimits();
        }

        var calibrations = await db.CalibrationProfiles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        foreach (var calibration in calibrations) calibration.Id = 0;

        var settings = await db.RuntimeSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AppRuntimeSettings();

        // v1 遗留字段（测试口径/条码/标签规格）取「当前激活配方」的值：
        // 全局列只是新建配方的默认值来源，导出时多半已经过期。
        var activeModel = models.FirstOrDefault(m =>
            string.Equals(m.ModelName, settings.ActiveModelName, StringComparison.OrdinalIgnoreCase));

        return new ConfigPackage
        {
            AppVersion = appVersion,
            CreatedAt = DateTime.Now,
            SourceMachine = Environment.MachineName,
            Note = note?.Trim() ?? string.Empty,
            Models = models,
            Calibrations = calibrations,
            Settings = ConfigSettings.From(settings, activeModel)
        };
    }

    public async Task<string> ExportAsync(
        string path,
        string appVersion,
        string? note = null,
        CancellationToken ct = default)
    {
        var package = await BuildAsync(appVersion, note, ct);
        await WriteAsync(package, path, ct);
        return path;
    }

    public static async Task WriteAsync(ConfigPackage package, string path, CancellationToken ct = default)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(package, JsonOptions);
        await File.WriteAllTextAsync(path, json, new UTF8Encoding(false), ct);
    }

    public static async Task<ConfigPackage> ReadAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path))
            throw new ConfigPackageException($"File not found: {path}");

        ConfigPackage? package;
        try
        {
            string json = await File.ReadAllTextAsync(path, ct);
            package = JsonSerializer.Deserialize<ConfigPackage>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ConfigPackageException("Invalid JSON: " + ex.Message, ex);
        }

        if (package == null)
            throw new ConfigPackageException("Empty configuration package.");

        // 手改过的 JSON 可能把集合写成 null，统一补默认值，避免后续空引用
        Normalize(package);

        return package;
    }

    /// <summary>结构性校验：schema/版本、机型限值与时间、标定档、标签尺寸等。</summary>
    public static IReadOnlyList<ConfigValidationIssue> Validate(ConfigPackage package)
    {
        Normalize(package);
        var issues = new List<ConfigValidationIssue>();

        if (!string.Equals(package.Schema, ConfigPackageConstants.SchemaName, StringComparison.Ordinal))
            issues.Add(new ConfigValidationIssue("CfgErrSchema", package.Schema ?? string.Empty));

        if (package.SchemaVersion is < 1 or > ConfigPackageConstants.CurrentSchemaVersion)
            issues.Add(new ConfigValidationIssue("CfgErrVersion", package.SchemaVersion.ToString()));

        if (package.Models.Count == 0 && package.Calibrations.Count == 0)
            issues.Add(new ConfigValidationIssue("CfgErrEmpty"));

        var duplicateNames = package.Models
            .GroupBy(x => x.ModelName?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        foreach (var name in duplicateNames)
            issues.Add(new ConfigValidationIssue("CfgErrDuplicateModel", name));

        foreach (var model in package.Models)
        {
            string name = model.ModelName?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                issues.Add(new ConfigValidationIssue("CfgErrModelName"));
                continue;
            }

            // v3：限值按步骤逐项校验。只校验该步骤实际参与判定的指标，
            // 未判定的项（例如全闭的风量）不设约束，避免旧包里 0/0 被误判成非法。
            bool limitsOk = model.StepLimits.All(s =>
                (!TestSteps.JudgesPower(s.Step) || s.PowerLo <= s.PowerHi)
                && (!TestSteps.JudgesCurrent(s.Step) || s.CurLo <= s.CurHi)
                && (!TestSteps.JudgesFlow(s.Step) || s.QLo <= s.QHi)
                && (!TestSteps.JudgesVacuum(s.Step) || s.VacLo <= s.VacHi)
                && (!TestSteps.JudgesInletPower(s.Step) || s.P2Lo <= s.P2Hi)
                && (!TestSteps.JudgesEfficiency(s.Step) || s.EfficLo <= s.EfficHi));
            if (!limitsOk)
            {
                issues.Add(new ConfigValidationIssue("CfgErrModelLimits", name));
            }

            if (model.QTime < 1 || model.EtaTime < 1
                || (model.EnableEta2Test && model.EtaTime2 < 1)
                || (model.EnableEta3Test && model.EtaTime3 < 1)
                || model.VacTime < 1 || model.NgTime < 0)
            {
                issues.Add(new ConfigValidationIssue("CfgErrModelTimes", name));
            }

            if (model.PHosize <= 0
                || (model.EnableEta2Test && model.PHosize2 <= 0)
                || (model.EnableEta3Test && model.PHosize3 <= 0)
                || model.OpenHosize <= 0)
                issues.Add(new ConfigValidationIssue("CfgErrModelHoles", name));

            if (model.RotateVol <= 0)
                issues.Add(new ConfigValidationIssue("CfgErrModelVoltage", name));

            // 标签尺寸与 DC 口径自 v2 起按机型存放，校验也必须逐机型做，不能再只看全局。
            if (model.LabelWidthMm is < 20 or > 150 || model.LabelHeightMm is < 15 or > 150)
                issues.Add(new ConfigValidationIssue("CfgErrLabelSize", name));

            if (model.DcVoltageThreshold <= 0 || model.DcSeriesMultiplier < 1)
                issues.Add(new ConfigValidationIssue("CfgErrDcSettings", name));

            if (model.CalibrationProfileKey is not ("" or "Amend3a" or "Amend3b"))
                issues.Add(new ConfigValidationIssue("CfgErrCalibrationKey", model.CalibrationProfileKey ?? string.Empty));
        }

        foreach (var calibration in package.Calibrations)
        {
            if (calibration.ProfileKey is not ("Amend3a" or "Amend3b"))
                issues.Add(new ConfigValidationIssue("CfgErrCalibrationKey", calibration.ProfileKey ?? string.Empty));

            if (calibration.KP2 <= 0 || calibration.KEta <= 0 || calibration.KOpenQ <= 0
                || calibration.KOpenCur <= 0 || calibration.KOpenPow <= 0
                || calibration.KShutH <= 0 || calibration.KRpm <= 0)
            {
                issues.Add(new ConfigValidationIssue("CfgErrCalibrationFactor", calibration.ProfileKey ?? string.Empty));
            }
        }

        var s = package.Settings;
        if (s.DefaultTempC is < -20 or > 60 || s.DefaultHumidityRh is < 0 or > 100
            || s.DefaultPressureKpa is < 80 or > 110)
        {
            issues.Add(new ConfigValidationIssue("CfgErrEnvDefaults"));
        }

        return issues;
    }

    public async Task<ConfigPackagePreview> PreviewAsync(
        ConfigPackage package,
        string currentAppVersion,
        CancellationToken ct = default)
    {
        Normalize(package);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var existing = await db.VacuumSettings.AsNoTracking()
            .Select(x => x.ModelName)
            .ToListAsync(ct);
        var existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        var newModels = package.Models
            .Where(x => !existingSet.Contains(x.ModelName?.Trim() ?? string.Empty))
            .Select(x => x.ModelName)
            .ToList();

        var updatedModels = package.Models
            .Where(x => existingSet.Contains(x.ModelName?.Trim() ?? string.Empty))
            .Select(x => x.ModelName)
            .ToList();

        var warnings = new List<string>();
        if (package.Models.Count == 0)
            warnings.Add("CfgWarnNoModels");

        if (!string.IsNullOrWhiteSpace(package.Settings.ActiveModelName)
            && !existingSet.Contains(package.Settings.ActiveModelName)
            && !package.Models.Any(x => string.Equals(x.ModelName, package.Settings.ActiveModelName, StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add("CfgWarnActiveModelMissing");
        }

        if (!string.IsNullOrWhiteSpace(package.AppVersion)
            && !string.Equals(package.AppVersion, currentAppVersion, StringComparison.Ordinal))
        {
            warnings.Add("CfgWarnVersionDiff");
        }

        return new ConfigPackagePreview(
            SourceMachine: package.SourceMachine,
            CreatedAt: package.CreatedAt,
            AppVersion: package.AppVersion,
            Note: package.Note,
            NewModels: newModels,
            UpdatedModels: updatedModels,
            CalibrationCount: package.Calibrations.Count,
            Warnings: warnings);
    }

    public async Task<ConfigImportResult> ImportAsync(
        ConfigPackage package,
        ConfigImportScope scope,
        string backupDirectory,
        string currentAppVersion,
        CancellationToken ct = default)
    {
        Normalize(package);
        var issues = Validate(package);
        if (issues.Count > 0)
            throw new ConfigPackageException($"Invalid package: {string.Join("; ", issues.Select(x => x.Code))}");

        // 导入前先整包备份当前配置：误导入可原路退回
        Directory.CreateDirectory(backupDirectory);
        string backupPath = Path.Combine(
            backupDirectory,
            $"ConfigBackup_{DateTime.Now:yyyyMMdd_HHmmss_fff}{ConfigPackageConstants.FileExtension}");
        var current = await BuildAsync(currentAppVersion, "auto backup before import", ct);
        await WriteAsync(current, backupPath, ct);

        int added = 0, updated = 0, calibrations = 0;

        await using var db = await _factory.CreateDbContextAsync(ct);

        if (scope.HasFlag(ConfigImportScope.Models))
        {
            // 必须 Include 分步限值：否则 CopyModel 里的 Clear 看不到已有行，
            // 会再插 5 行同 (ModelId, Step) 的记录，撞唯一索引。
            var existing = await db.VacuumSettings
                .Include(x => x.StepLimits)
                .ToListAsync(ct);
            var byName = existing.ToDictionary(x => x.ModelName, StringComparer.OrdinalIgnoreCase);

            foreach (var model in package.Models)
            {
                string name = model.ModelName.Trim();
                if (byName.TryGetValue(name, out var target))
                {
                    CopyModel(model, target);
                    updated++;
                }
                else
                {
                    var copy = new VacuumModelSetting { AddTime = DateTime.Now };
                    CopyModel(model, copy);
                    db.VacuumSettings.Add(copy);
                    byName[name] = copy;
                    added++;
                }
            }
        }

        if (scope.HasFlag(ConfigImportScope.Calibration))
        {
            var existing = await db.CalibrationProfiles.ToListAsync(ct);
            var byKey = existing.ToDictionary(x => x.ProfileKey, StringComparer.OrdinalIgnoreCase);

            foreach (var calibration in package.Calibrations)
            {
                if (byKey.TryGetValue(calibration.ProfileKey, out var target))
                {
                    CopyCalibration(calibration, target);
                }
                else
                {
                    var copy = new CalibrationProfile { ProfileKey = calibration.ProfileKey };
                    CopyCalibration(calibration, copy);
                    db.CalibrationProfiles.Add(copy);
                    byKey[calibration.ProfileKey] = copy;
                }
                calibrations++;
            }
        }

        if (scope.HasFlag(ConfigImportScope.Runtime) || scope.HasFlag(ConfigImportScope.Label))
        {
            var runtime = await db.RuntimeSettings.FirstOrDefaultAsync(ct);
            if (runtime == null)
            {
                runtime = new AppRuntimeSettings();
                db.RuntimeSettings.Add(runtime);
            }

            if (scope.HasFlag(ConfigImportScope.Runtime))
            {
                package.Settings.ApplyRuntimeTo(runtime);

                // 激活机型必须真实存在，否则主界面会落到空白机型
                bool activeExists = await db.VacuumSettings.AnyAsync(x => x.ModelName == runtime.ActiveModelName, ct)
                                    || (scope.HasFlag(ConfigImportScope.Models)
                                        && package.Models.Any(x => string.Equals(x.ModelName, runtime.ActiveModelName, StringComparison.OrdinalIgnoreCase)));
                if (!activeExists)
                {
                    var fallback = await db.VacuumSettings.OrderBy(x => x.Id).Select(x => x.ModelName).FirstOrDefaultAsync(ct);
                    if (!string.IsNullOrWhiteSpace(fallback)) runtime.ActiveModelName = fallback;
                }
            }

            if (scope.HasFlag(ConfigImportScope.Label))
                package.Settings.ApplyLabelTo(runtime);
        }

        await db.SaveChangesAsync(ct);

        return new ConfigImportResult(added, updated, calibrations, backupPath);
    }

    private static void Normalize(ConfigPackage package)
    {
        package.Models ??= new List<VacuumModelSetting>();
        package.Calibrations ??= new List<CalibrationProfile>();
        package.Settings ??= new ConfigSettings();

        // v1 → v2：旧包把「测试项开关 / 真空口径 / DC 缩放 / 标签尺寸 / 条码」放在 Settings 上。
        // v2 起这些参数随配方走，机型里没有值就用旧包的全局值补齐，
        // 否则导入后所有机型会退化成实体默认值（例如 DC 阈值 0 导致串联系数失效）。
        if (package.SchemaVersion < 2)
        {
            foreach (var model in package.Models)
                package.Settings.ApplyLegacyTestSettingsTo(model);
        }

        // v2 → v3：旧包只有整机一套限值。给每个步骤复制一份，行为与升级前一致；
        // 现场再按实际孔板逐档调整。幂等：包里已经带了分步限值的不受影响。
        foreach (var model in package.Models)
            model.EnsureStepLimits();
    }

    private static void CopyModel(VacuumModelSetting source, VacuumModelSetting target)
    {
        target.ModelName = source.ModelName.Trim();
        target.LineNum = source.LineNum;
        target.OpenPowerHi = source.OpenPowerHi;
        target.OpenPowerLo = source.OpenPowerLo;
        target.QHi = source.QHi;
        target.QLo = source.QLo;
        target.EfficHi = source.EfficHi;
        target.EfficLo = source.EfficLo;
        target.P2Hi = source.P2Hi;
        target.P2Lo = source.P2Lo;
        target.VacuumHi = source.VacuumHi;
        target.VacuumLo = source.VacuumLo;
        target.P3Hi = source.P3Hi;
        target.P3Lo = source.P3Lo;
        target.OpenCurHi = source.OpenCurHi;
        target.OpenCurLo = source.OpenCurLo;
        target.PHosize = source.PHosize;
        target.PHosize2 = source.PHosize2;
        target.PHosize3 = source.PHosize3;
        target.OpenHosize = source.OpenHosize;
        target.QTime = source.QTime;
        target.EtaTime = source.EtaTime;
        target.EtaTime2 = source.EtaTime2;
        target.EtaTime3 = source.EtaTime3;
        target.VacTime = source.VacTime;
        target.RotateVol = source.RotateVol;
        target.UnitIsLiterPerSec = source.UnitIsLiterPerSec;
        target.NgTime = source.NgTime;
        // v2 新增：随配方走的测试口径与标签规格
        target.EnableOpenTest = source.EnableOpenTest;
        target.EnableEta1Test = source.EnableEta1Test;
        target.EnableEta2Test = source.EnableEta2Test;
        target.EnableEta3Test = source.EnableEta3Test;
        target.EnableVacTest = source.EnableVacTest;
        target.LegacyDivideMaxHBy3 = source.LegacyDivideMaxHBy3;
        target.DcVoltageThreshold = source.DcVoltageThreshold;
        target.DcSeriesMultiplier = source.DcSeriesMultiplier;
        target.UseBarcode = source.UseBarcode;
        target.LabelWidthMm = source.LabelWidthMm;
        target.LabelHeightMm = source.LabelHeightMm;
        target.AutoPrintLabel = source.AutoPrintLabel;
        target.CalibrationProfileKey = source.CalibrationProfileKey?.Trim() ?? string.Empty;
        target.StepOrder = source.StepOrder?.Trim() ?? string.Empty;

        // v3：分步限值按步骤 upsert。先补齐缺失步骤（用旧共享值），
        // 再覆盖包内带来的步骤 —— 直接 Clear 会删掉包内没写的档，现场就会丢配置。
        target.EnsureStepLimits();
        foreach (var step in source.StepLimits)
        {
            var t = target.StepLimits.FirstOrDefault(
                x => string.Equals(x.Step, step.Step, StringComparison.OrdinalIgnoreCase));
            if (t == null)
            {
                t = new ModelStepLimit { Step = step.Step };
                target.StepLimits.Add(t);
            }

            t.PowerLo = step.PowerLo;
            t.PowerHi = step.PowerHi;
            t.CurLo = step.CurLo;
            t.CurHi = step.CurHi;
            t.QLo = step.QLo;
            t.QHi = step.QHi;
            t.VacLo = step.VacLo;
            t.VacHi = step.VacHi;
            t.P2Lo = step.P2Lo;
            t.P2Hi = step.P2Hi;
            t.EfficLo = step.EfficLo;
            t.EfficHi = step.EfficHi;
            t.JudgedItems = step.JudgedItems ?? string.Empty;
        }
    }

    private static void CopyCalibration(CalibrationProfile source, CalibrationProfile target)
    {
        target.KP2 = source.KP2;
        target.KEta = source.KEta;
        target.KOpenQ = source.KOpenQ;
        target.KOpenCur = source.KOpenCur;
        target.KOpenPow = source.KOpenPow;
        target.KShutH = source.KShutH;
        target.KRpm = source.KRpm;
        target.StandardVoltage = source.StandardVoltage;
    }
}
