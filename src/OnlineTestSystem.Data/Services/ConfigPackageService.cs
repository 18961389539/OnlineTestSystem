using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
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

        // 按箱型标定系数（旧程序口径）：导出 BoxB / BoxA 两套；旧库缺行时从历史 Amend/Default 行回退。
        var allCalibrations = await db.CalibrationProfiles.AsNoTracking().OrderBy(x => x.Id).ToListAsync(ct);
        var boxBSource = allCalibrations.FirstOrDefault(x =>
                             string.Equals(x.ProfileKey, CalibrationProfile.BoxBProfileKey, StringComparison.OrdinalIgnoreCase))
                         ?? allCalibrations.FirstOrDefault(x =>
                             string.Equals(x.ProfileKey, CalibrationProfile.DefaultProfileKey, StringComparison.OrdinalIgnoreCase))
                         ?? allCalibrations.FirstOrDefault(x =>
                             string.Equals(x.ProfileKey, "Amend3a", StringComparison.OrdinalIgnoreCase))
                         ?? allCalibrations.FirstOrDefault();
        var boxASource = allCalibrations.FirstOrDefault(x =>
                             string.Equals(x.ProfileKey, CalibrationProfile.BoxAProfileKey, StringComparison.OrdinalIgnoreCase))
                         ?? allCalibrations.FirstOrDefault(x =>
                             string.Equals(x.ProfileKey, "Amend3b", StringComparison.OrdinalIgnoreCase))
                         ?? allCalibrations.FirstOrDefault(x =>
                             string.Equals(x.ProfileKey, CalibrationProfile.DefaultProfileKey, StringComparison.OrdinalIgnoreCase))
                         ?? boxBSource;
        var calibrations = new List<CalibrationProfile>();
        if (boxBSource != null)
            calibrations.Add(CloneCalibrationForExport(boxBSource, CalibrationProfile.BoxBProfileKey));
        if (boxASource != null)
            calibrations.Add(CloneCalibrationForExport(boxASource, CalibrationProfile.BoxAProfileKey));

        var settings = await db.RuntimeSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AppRuntimeSettings();

        return new ConfigPackage
        {
            AppVersion = appVersion,
            CreatedAt = DateTime.Now,
            SourceMachine = Environment.MachineName,
            Note = note?.Trim() ?? string.Empty,
            Models = models,
            Calibrations = calibrations,
            Settings = ConfigSettings.From(settings)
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

        // 原子替换：直接覆写时若断电或进程被结束，磁盘上会留半截 JSON，
        // 下次读进来直接判「配置包无效」，而用户原来那份配置已经被覆盖没了。
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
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
            issues.Add(new ConfigValidationIssue(ConfigErrorCodes.Schema, package.Schema ?? string.Empty));

        if (package.SchemaVersion != ConfigPackageConstants.CurrentSchemaVersion)
            issues.Add(new ConfigValidationIssue(ConfigErrorCodes.Version, package.SchemaVersion.ToString()));

        if (package.Models.Count == 0 && package.Calibrations.Count == 0)
            issues.Add(new ConfigValidationIssue(ConfigErrorCodes.Empty));

        var duplicateNames = package.Models
            .GroupBy(x => x.ModelName?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        foreach (var name in duplicateNames)
            issues.Add(new ConfigValidationIssue(ConfigErrorCodes.DuplicateModel, name));

        foreach (var model in package.Models)
        {
            string name = model.ModelName?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelName));
                continue;
            }

            // 限值按步骤逐项校验。只校验启用步骤里实际参与判定的指标，
            // 未判定/停用步骤的项不设约束；每个步骤都必须有独立限值。
            bool allStepsPresent = TestSteps.All.All(step => model.StepLimits.Any(
                s => string.Equals(s.Step, step, StringComparison.OrdinalIgnoreCase)));
            bool limitsOk = allStepsPresent && model.StepLimits.All(s =>
                !model.IsStepEnabled(s.Step)
                || ((!s.IsJudged(JudgeItemKeys.Power) || s.PowerLo <= s.PowerHi)
                    && (!s.IsJudged(JudgeItemKeys.Current) || s.CurLo <= s.CurHi)
                    && (!s.IsJudged(JudgeItemKeys.Flow) || s.QLo <= s.QHi)
                    && (!s.IsJudged(JudgeItemKeys.Vacuum) || s.VacLo <= s.VacHi)
                    && (!s.IsJudged(JudgeItemKeys.InletPower) || s.P2Lo <= s.P2Hi)
                    && (!s.IsJudged(JudgeItemKeys.InletEfficiency) || s.EfficLo <= s.EfficHi)));
            if (!limitsOk)
            {
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelLimits, name));
            }

            if ((model.EnableOpenTest && model.QTime < 1)
                || (model.EnableEta1Test && model.EtaTime < 1)
                || (model.EnableEta2Test && model.EtaTime2 < 1)
                || (model.EnableEta3Test && model.EtaTime3 < 1)
                || (model.EnableVacTest && model.VacTime < 1)
                || model.NgTime < 0)
            {
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelTimes, name));
            }

            if ((model.EnableOpenTest && model.OpenHosize <= 0)
                || (model.EnableEta1Test && model.PHosize <= 0)
                || (model.EnableEta2Test && model.PHosize2 <= 0)
                || (model.EnableEta3Test && model.PHosize3 <= 0))
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelHoles, name));

            // 旧版电压口径：试验电压来自全局设置（RATEVOLTAGE），不再按配方电压拦截导入。

            if (model.LabelWidthMm is < 20 or > 150 || model.LabelHeightMm is < 15 or > 150)
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.LabelSize, name));

            // 环境允许范围随配方走：非法范围会让引擎无法区分「传感器故障」与「实际超限」，
            // 导入阶段就拦截，避免现场以默认范围继续生产。
            if (!model.EnvironmentRange.IsValid
                || model.EnvHumidityMinRh < 0 || model.EnvHumidityMaxRh > 100
                || model.EnvPressureMinKpa <= 0 || model.EnvPressureMaxKpa > 200
                || !Enum.IsDefined(model.EnvironmentRequirementMode))
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.EnvDefaults, name));

            // 终态前置条件（v3.8）：仅测量模式不能与申报值判定并存；
            // 非仅测量模式的每个启用步骤必须有判定项；申报值所需步骤必须启用。
            if (model.MeasurementOnlyMode && model.DeclaredValuesParticipateInJudgement)
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelVerdict, name));
            if (model.DeclaredValuesParticipateInJudgement
                && ((model.DeclaredInputPowerW > 0 && !model.EnableOpenTest)
                    || ((model.DeclaredSuctionPowerW > 0 || model.DeclaredEfficiencyPct > 0)
                        && !(model.EnableEta1Test || model.EnableEta2Test || model.EnableEta3Test))))
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelVerdict, name));
            if (!model.MeasurementOnlyMode
                && model.EffectiveStepOrder.Where(model.IsStepEnabled)
                    .Any(step => model.GetStepLimit(step).EffectiveItems.Count == 0))
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelVerdict, name));

            // 配方箱型标定档键：空串（按标准回退）或已知 BoxA/BoxB/历史键。
            if (!string.IsNullOrWhiteSpace(model.CalibrationProfileKey)
                && TestBoxes.NormalizeProfileKey(model.CalibrationProfileKey) is null)
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.CalibrationKey, model.CalibrationProfileKey ?? string.Empty));
        }

        foreach (var calibration in package.Calibrations)
        {
            // 当前只接受 BoxB/BoxA；兼容旧配置包里的 Default/Amend3a/Amend3b（导入时映射到对应箱型）。
            if (TestBoxes.NormalizeProfileKey(calibration.ProfileKey) is null)
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.CalibrationKey, calibration.ProfileKey ?? string.Empty));

            if (calibration.KP2 <= 0 || calibration.KEta <= 0 || calibration.KOpenQ <= 0
                || calibration.KOpenCur <= 0 || calibration.KOpenPow <= 0
                || calibration.KShutH <= 0 || calibration.KRpm <= 0
                || !OnlineTestSystem.Core.Services.CalibrationHoleFactors.IsValidJson(calibration.HoleFactorsJson))
            {
                issues.Add(new ConfigValidationIssue(ConfigErrorCodes.CalibrationFactor, calibration.ProfileKey ?? string.Empty));
            }
        }

        var s = package.Settings;
        if (s.DefaultTempC is < -20 or > 60 || s.DefaultHumidityRh is < 0 or > 100
            || s.DefaultPressureKpa is < 80 or > 110
            || !Enum.IsDefined(s.EnvironmentProcessingPolicy))
        {
            issues.Add(new ConfigValidationIssue(ConfigErrorCodes.EnvDefaults));
        }

        // 全局电压设置（旧版 RATEVOLTAGE / VolDiffer / DCVCompensation / DCVDecimalPlaces）
        if (!double.IsFinite(s.TestVoltage) || s.TestVoltage <= 0
            || !double.IsFinite(s.VoltageDifferenceLimitV) || s.VoltageDifferenceLimitV < 0
            || !double.IsFinite(s.DcVoltageCompensation)
            || s.DcVoltageDecimalPlaces is < 0 or > 6)
        {
            issues.Add(new ConfigValidationIssue(ConfigErrorCodes.ModelVoltage, "GlobalVoltage"));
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

        // 导入是「读现有配方 → 合并 → 写回」的多语句事务，必须与保存配方/切换机型串行化，
        // 否则两个入口同时改同一个机型会出现「后写的覆盖先写的」而且谁都不知道。
        using var write = await DatabaseWriteGate.EnterAuditAsync(ct);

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
            // 旧配置包只有一个 Default/Amend 行（旧的统一标定），导入时同时写入 BoxB 和 BoxA；
            // 新配置包含 BoxB/BoxA 两行，按各自箱型分别导入。
            var explicitBoxes = package.Calibrations
                .Where(x => TestBoxes.FromProfileKey(x.ProfileKey).HasValue)
                .ToList();
            var imports = new List<(CalibrationProfile Source, string TargetKey)>();
            if (explicitBoxes.Count > 0)
            {
                foreach (var source in explicitBoxes)
                {
                    TestBox box = TestBoxes.FromProfileKey(source.ProfileKey)!.Value;
                    imports.Add((source, TestBoxes.ProfileKey(box)));
                }
            }
            else
            {
                foreach (var source in package.Calibrations)
                {
                    imports.Add((source, CalibrationProfile.BoxBProfileKey));
                    imports.Add((source, CalibrationProfile.BoxAProfileKey));
                }
            }

            foreach (var (source, targetKey) in imports)
            {
                var target = await db.CalibrationProfiles
                    .FirstOrDefaultAsync(x => x.ProfileKey == targetKey, ct);
                if (target == null)
                {
                    target = new CalibrationProfile { ProfileKey = targetKey };
                    db.CalibrationProfiles.Add(target);
                }
                CopyCalibration(source, target);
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
    }

    private static void CopyModel(VacuumModelSetting source, VacuumModelSetting target)
    {
        // 复制逻辑单点维护在 VacuumModelSetting.CopyValuesFrom，与保存配方共用一份；
        // 导入配置包需要改机型名，保存现有配方不需要。
        target.CopyValuesFrom(source, includeModelName: true);
    }

    private static CalibrationProfile CloneCalibrationForExport(CalibrationProfile source, string targetKey)
    {
        var clone = new CalibrationProfile { Id = 0, ProfileKey = targetKey };
        CopyCalibration(source, clone);
        return clone;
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
        target.HoleFactorsJson = source.HoleFactorsJson ?? string.Empty;
        target.CertificateNo = source.CertificateNo;
        target.CalibratedAt = source.CalibratedAt;
        target.ValidUntil = source.ValidUntil;
        target.Laboratory = source.Laboratory;
        target.StandardDeviceModel = source.StandardDeviceModel;
        target.StandardDeviceSerialNumber = source.StandardDeviceSerialNumber;
        target.UncertaintyPct = source.UncertaintyPct;
    }
}
