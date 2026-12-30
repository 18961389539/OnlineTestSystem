using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 专业报告服务：站配置、报告编号、七类模板的数据装配与签发记录。
/// 所有模板共用 <see cref="TestReportDataBuilder"/> 的限值快照口径，
/// 避免「报告算一套、记录算另一套」。
/// </summary>
public sealed class ProfessionalReportService
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        WriteIndented = false
    };

    private static readonly SemaphoreSlim ReportNoLock = new(1, 1);

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly TestReportDataBuilder _builder = new();

    public ProfessionalReportService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    // ── 站配置 ─────────────────────────────────────────────────────────

    public async Task<ReportStationProfile> GetStationProfileAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var profile = await db.ReportStationProfiles.AsNoTracking().FirstOrDefaultAsync(ct);
        return profile ?? new ReportStationProfile();
    }

    public async Task<ReportStationProfile> SaveStationProfileAsync(
        ReportStationProfile profile,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        await using var db = await _factory.CreateDbContextAsync(ct);
        var existing = await db.ReportStationProfiles.FirstOrDefaultAsync(ct);
        if (existing == null)
        {
            profile.Id = 0;
            profile.UpdatedAt = DateTime.Now;
            db.ReportStationProfiles.Add(profile);
        }
        else
        {
            existing.CompanyName = profile.CompanyName.Trim();
            existing.CompanyAddress = profile.CompanyAddress.Trim();
            existing.CompanyContact = profile.CompanyContact.Trim();
            existing.LogoPath = profile.LogoPath.Trim();
            existing.DeviceCode = profile.DeviceCode.Trim();
            existing.StationCode = profile.StationCode.Trim();
            existing.LineCode = profile.LineCode.Trim();
            existing.IoModel = profile.IoModel.Trim();
            existing.IoSerialNumber = profile.IoSerialNumber.Trim();
            existing.PowerMeterModel = profile.PowerMeterModel.Trim();
            existing.PowerMeterSerialNumber = profile.PowerMeterSerialNumber.Trim();
            existing.PressureMeterModel = profile.PressureMeterModel.Trim();
            existing.PressureMeterSerialNumber = profile.PressureMeterSerialNumber.Trim();
            existing.TempHumiModel = profile.TempHumiModel.Trim();
            existing.TempHumiSerialNumber = profile.TempHumiSerialNumber.Trim();
            existing.StandardVersion = profile.StandardVersion.Trim();
            existing.MethodNumber = profile.MethodNumber.Trim();
            existing.ReportNoPrefix = NormalizePrefix(profile.ReportNoPrefix);
            existing.TemplateVersion = string.IsNullOrWhiteSpace(profile.TemplateVersion)
                ? ReportTemplateCatalog.CurrentVersion
                : profile.TemplateVersion.Trim();
            existing.UpdatedAt = DateTime.Now;
            profile = existing;
        }

        await db.SaveChangesAsync(ct);
        return profile;
    }

    // ── 报告编号 ───────────────────────────────────────────────────────

    /// <summary>按 RPT-YYYYMMDD-#### 规则生成当日流水号；重打报告复用已签发编号。</summary>
    public async Task<string> NextReportNoAsync(string? prefix, DateTime date, CancellationToken ct = default)
    {
        string normalized = NormalizePrefix(prefix);
        string day = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string head = $"{normalized}-{day}-";

        await ReportNoLock.WaitAsync(ct);
        try
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var numbers = await db.ReportIssuances
                .AsNoTracking()
                .Where(x => x.ReportNo.StartsWith(head))
                .Select(x => x.ReportNo)
                .ToListAsync(ct);

            int max = 0;
            foreach (string number in numbers)
            {
                string tail = number[head.Length..];
                if (int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                    max = Math.Max(max, value);
            }

            return $"{head}{max + 1:0000}";
        }
        finally
        {
            ReportNoLock.Release();
        }
    }

    // ── 数据装配 ───────────────────────────────────────────────────────

    public async Task<ProfessionalReportData> BuildAsync(
        ReportRequest request,
        ReportTexts texts,
        string generatedBy,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(texts);

        var profile = await GetStationProfileAsync(ct);
        var records = await LoadRecordsAsync(request, ct);
        var primary = records.FirstOrDefault();
        var legacy = primary == null
            ? null
            : _builder.Build(primary, texts);
        var snapshot = primary == null ? null : SpecSnapshot.TryParse(primary.SpecSnapshotJson);
        var calibration = await LoadCalibrationAsync(primary, request, ct);

        var products = records
            .OrderByDescending(x => x.AddTime)
            .Take(Math.Clamp(request.MaxRecords, 1, 500))
            .Select(record => new ReportProductRow(
                record.Sn,
                record.ModelName,
                record.LineNum,
                record.AddTime,
                record.TestValue,
                string.IsNullOrWhiteSpace(record.OperatorDisplayName)
                    ? record.OperatorUserName
                    : record.OperatorDisplayName,
                BuildNgSummary(record, texts)))
            .ToList();

        var stepResults = primary == null
            ? Array.Empty<ReportStepResult>()
            : BuildStepResults(primary, snapshot, texts);

        var ngReasons = BuildNgReasons(stepResults, legacy, texts);
        var samplePoints = primary == null ? Array.Empty<ReportSamplePoint>() : ParseSamplePoints(primary.SamplePointsJson);

        var environment = legacy?.Environment ?? BuildEnvironmentInfo(primary, snapshot);
        var supply = BuildSupplyInfo(snapshot?.Supply);
        var station = BuildStationInfo(profile, snapshot);
        var instruments = BuildInstruments(profile, calibration);
        var batch = request.TemplateKind is ReportTemplateKind.BatchDelivery
            or ReportTemplateKind.FAT or ReportTemplateKind.SAT
            ? BuildBatchSummary(records, request)
            : null;
        var statistics = request.TemplateKind == ReportTemplateKind.EquipmentRepeatability
            ? BuildStatistics(records, request, texts)
            : null;
        var acceptance = request.TemplateKind is ReportTemplateKind.FAT or ReportTemplateKind.SAT
            ? (request.AcceptanceRows?.Count > 0
                ? request.AcceptanceRows
                : DefaultAcceptanceRows(request.TemplateKind))
            : null;

        string reportNo = await NextReportNoAsync(profile.ReportNoPrefix, DateTime.Now, ct);
        string result = DetermineOverallResult(request.TemplateKind, records, stepResults, declaredRows: legacy?.DeclaredRows, calibration);
        string templateVersion = string.IsNullOrWhiteSpace(profile.TemplateVersion)
            ? ReportTemplateCatalog.VersionOf(request.TemplateKind)
            : profile.TemplateVersion;

        return new ProfessionalReportData(
            ReportNo: reportNo,
            TemplateKind: request.TemplateKind,
            TemplateVersion: templateVersion,
            GeneratedAt: DateTime.Now,
            GeneratedBy: generatedBy,
            OperatorName: ResolveOperatorName(primary, generatedBy),
            ReviewerName: string.Empty,
            Status: "Issued",
            CustomerName: request.CustomerName,
            ProjectName: request.ProjectName,
            BatchNo: request.BatchNo,
            Remarks: request.Remarks,
            Station: station,
            Products: products,
            StepResults: stepResults,
            SamplePoints: samplePoints,
            DeclaredRows: legacy?.DeclaredRows ?? Array.Empty<ReportDeclaredRow>(),
            NgReasons: ngReasons,
            OverallResult: result,
            Environment: environment,
            Supply: supply,
            Calibration: BuildCalibrationInfo(calibration),
            Instruments: instruments,
            BatchSummary: batch,
            Statistics: statistics,
            AcceptanceRows: acceptance,
            Rows: legacy?.Rows ?? Array.Empty<ReportRow>(),
            PrimaryRecordId: primary?.RecId,
            Verdict: legacy?.Verdict);
    }

    /// <summary>保存签发记录，并把报告编号回写到单台测试记录。重复签发同一记录时复用首次编号。</summary>
    public async Task<ReportIssuance> IssueAsync(
        ProfessionalReportData data,
        string filePath,
        string contentHash,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);

        await using var db = await _factory.CreateDbContextAsync(ct);

        string recordId = data.PrimaryRecordId
                          ?? (data.Products.Count == 1
                              ? (await db.TestRecords.AsNoTracking()
                                  .Where(x => x.Sn == data.Products[0].Sn && x.AddTime == data.Products[0].TestTime)
                                  .Select(x => x.RecId)
                                  .FirstOrDefaultAsync(ct)) ?? string.Empty
                              : string.Empty);

        var issuance = new ReportIssuance
        {
            ReportNo = data.ReportNo,
            TemplateKind = data.TemplateKind,
            TemplateVersion = data.TemplateVersion,
            RecordId = recordId,
            BatchKey = data.BatchSummary == null
                ? string.Empty
                : $"{data.BatchSummary.From:yyyyMMdd}~{data.BatchSummary.To:yyyyMMdd}|{data.BatchSummary.ModelName}",
            GeneratedAt = data.GeneratedAt,
            GeneratedBy = data.GeneratedBy,
            ReviewedBy = data.ReviewerName,
            ReviewedAt = string.IsNullOrWhiteSpace(data.ReviewerName) ? null : data.GeneratedAt,
            Status = data.Status,
            FilePath = filePath,
            ContentHash = contentHash,
            SnapshotJson = JsonSerializer.Serialize(data, SnapshotJsonOptions)
        };
        db.ReportIssuances.Add(issuance);

        if (!string.IsNullOrWhiteSpace(recordId))
        {
            var record = await db.TestRecords.FirstOrDefaultAsync(x => x.RecId == recordId, ct);
            if (record != null)
            {
                record.ReportNo = string.IsNullOrWhiteSpace(record.ReportNo) ? data.ReportNo : record.ReportNo;
                record.ReportTemplateKind = data.TemplateKind;
                record.ReportTemplateVersion = data.TemplateVersion;
            }
        }

        await db.SaveChangesAsync(ct);
        return issuance;
    }

    public static string ComputeFileHash(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // ── 记录加载 ───────────────────────────────────────────────────────

    private async Task<List<TestRecord>> LoadRecordsAsync(ReportRequest request, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        IQueryable<TestRecord> query = db.TestRecords.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(request.RecordId))
        {
            query = query.Where(x => x.RecId == request.RecordId.Trim());
            return await query.ToListAsync(ct);
        }

        var from = request.From.Date;
        var toExclusive = request.To.Date.AddDays(1);
        query = query.Where(x => x.AddTime >= from && x.AddTime < toExclusive);

        if (!string.IsNullOrWhiteSpace(request.ModelName))
            query = query.Where(x => x.ModelName == request.ModelName.Trim());

        if (!string.IsNullOrWhiteSpace(request.Sn))
            query = query.Where(x => x.Sn == request.Sn.Trim());

        if (request.TemplateKind == ReportTemplateKind.EquipmentRepeatability
            || request.TemplateKind == ReportTemplateKind.StandardSampleCheck)
        {
            return await query.OrderByDescending(x => x.AddTime)
                .Take(Math.Clamp(request.MaxRecords, 1, 500))
                .ToListAsync(ct);
        }

        return await query.OrderByDescending(x => x.AddTime)
            .Take(Math.Clamp(request.MaxRecords, 1, 500))
            .ToListAsync(ct);
    }

    private async Task<CalibrationProfile> LoadCalibrationAsync(
        TestRecord? record,
        ReportRequest request,
        CancellationToken ct)
    {
        string key = GetCalibrationKey(record);
        await using var db = await _factory.CreateDbContextAsync(ct);
        var profiles = await db.CalibrationProfiles.AsNoTracking().ToListAsync(ct);
        var profile = profiles.FirstOrDefault(x => string.Equals(x.ProfileKey, key, StringComparison.OrdinalIgnoreCase))
                      ?? profiles.FirstOrDefault(x => x.ProfileKey == "Amend3a")
                      ?? new CalibrationProfile();

        // 需求：标定报告允许只选择档位，不依赖历史记录。
        if (!string.IsNullOrWhiteSpace(request.ModelName) && string.IsNullOrWhiteSpace(key))
        {
            var model = await db.VacuumSettings.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ModelName == request.ModelName.Trim(), ct);
            if (model != null && !string.IsNullOrWhiteSpace(model.CalibrationProfileKey))
            {
                profile = profiles.FirstOrDefault(x =>
                              string.Equals(x.ProfileKey, model.CalibrationProfileKey, StringComparison.OrdinalIgnoreCase))
                          ?? profile;
            }
        }

        return profile;
    }

    private static string GetCalibrationKey(TestRecord? record)
    {
        var snapshot = record == null ? null : SpecSnapshot.TryParse(record.SpecSnapshotJson);
        return snapshot?.CalibrationProfile ?? string.Empty;
    }

    // ── 报告内容构建 ───────────────────────────────────────────────────

    private static ReportStationInfo BuildStationInfo(ReportStationProfile profile, SpecSnapshot? snapshot)
    {
        var standard = TestStandardCatalog.Parse(snapshot?.Standard);
        string method = string.IsNullOrWhiteSpace(profile.MethodNumber)
            ? TestStandardCatalog.Get(standard).MethodName
            : profile.MethodNumber;
        return new ReportStationInfo(
            profile.CompanyName,
            profile.CompanyAddress,
            profile.CompanyContact,
            profile.LogoPath,
            profile.DeviceCode,
            profile.StationCode,
            profile.LineCode,
            TestStandardCatalog.Get(standard).Code,
            profile.StandardVersion,
            method);
    }

    private static IReadOnlyList<ReportInstrumentInfo> BuildInstruments(
        ReportStationProfile profile,
        CalibrationProfile calibration)
    {
        var list = new List<ReportInstrumentInfo>(4);
        void Add(string name, string model, string serial)
        {
            if (string.IsNullOrWhiteSpace(model) && string.IsNullOrWhiteSpace(serial)) return;
            list.Add(new ReportInstrumentInfo(name, model, serial));
        }

        Add("IO", profile.IoModel, profile.IoSerialNumber);
        Add("Power meter", profile.PowerMeterModel, profile.PowerMeterSerialNumber);
        Add("Pressure meter", profile.PressureMeterModel, profile.PressureMeterSerialNumber);
        Add("Temp/Humidity", profile.TempHumiModel, profile.TempHumiSerialNumber);

        if (!string.IsNullOrWhiteSpace(calibration.StandardDeviceModel)
            || !string.IsNullOrWhiteSpace(calibration.StandardDeviceSerialNumber))
        {
            list.Add(new ReportInstrumentInfo(
                "Calibration standard",
                calibration.StandardDeviceModel,
                calibration.StandardDeviceSerialNumber,
                calibration.CertificateNo,
                calibration.ValidUntil));
        }

        return list;
    }

    private static ReportEnvironmentInfo BuildEnvironmentInfo(TestRecord? record, SpecSnapshot? snapshot)
    {
        if (record == null)
        {
            return new ReportEnvironmentInfo(
                null, null, null, null, null, null,
                string.Empty, string.Empty, null, null, null, null, null, false, null, null);
        }

        return new ReportEnvironmentInfo(
            TemperatureC: record.EnvTempC,
            HumidityRh: record.EnvHumiRh,
            PressureKpa: record.EnvPressureKpa,
            RawTemperatureC: snapshot?.EnvironmentRawTempC,
            RawHumidityRh: snapshot?.EnvironmentRawHumidityRh,
            RawPressureKpa: snapshot?.EnvironmentRawPressureKpa,
            Quality: snapshot?.EnvironmentQuality ?? string.Empty,
            Source: snapshot?.EnvironmentSource ?? string.Empty,
            Policy: null,
            Requirement: null,
            ReasonCode: snapshot?.EnvironmentReasonCode,
            SensorId: snapshot?.EnvironmentSensorId,
            SampledAt: null,
            UsesFallback: !string.IsNullOrWhiteSpace(snapshot?.EnvironmentFallbackFields),
            MeetsRequirement: null,
            Summary: null);
    }

    private static ReportSupplyInfo BuildSupplyInfo(SupplySnapshot? supply)
    {
        if (supply == null)
        {
            return new ReportSupplyInfo(
                string.Empty, 0, 0, 0, null, null, null, null, null, string.Empty, false);
        }

        return new ReportSupplyInfo(
            supply.Device,
            supply.SetVoltage,
            supply.SetFrequencyHz,
            supply.SetCurrentLimitA,
            supply.MeasuredVoltage,
            supply.MeasuredFrequencyHz,
            supply.MaxVoltageDeviationPct,
            supply.MaxFrequencyDeviationPct,
            supply.WithinTolerance,
            supply.SerialNumber,
            supply.BatterySubstitute);
    }

    private static ReportCalibrationInfo BuildCalibrationInfo(CalibrationProfile profile)
        => new(
            profile.ProfileKey,
            profile.CertificateNo,
            profile.CalibratedAt,
            profile.ValidUntil,
            profile.Laboratory,
            profile.StandardDeviceModel,
            profile.StandardDeviceSerialNumber,
            profile.UncertaintyPct,
            profile.KP2,
            profile.KEta,
            profile.KOpenQ,
            profile.KOpenCur,
            profile.KOpenPow,
            profile.KShutH,
            profile.KRpm,
            profile.StandardVoltage);

    /// <summary>
    /// 按步骤重建判定详情。数据全部来自记录字段 + 冻结快照，
    /// 不依赖当前配方；历史记录也能还原测试当时的限值与判定开关。
    /// </summary>
    public IReadOnlyList<ReportStepResult> BuildStepResults(
        TestRecord record,
        SpecSnapshot? snapshot,
        ReportTexts texts)
    {
        if (snapshot == null || snapshot.StepLimits.Count == 0)
            return Array.Empty<ReportStepResult>();

        var results = new List<ReportStepResult>(snapshot.StepLimits.Count);

        foreach (var limit in snapshot.StepLimits)
        {
            string step = limit.Step;
            var items = new List<ReportStepItem>(6);

            void Add(string key, string label, double value, string unit, double lo, double hi)
            {
                bool judged = limit.IsJudged(key);
                ReportItemStatus status;
                string? reason = null;

                if (!judged)
                {
                    status = ReportItemStatus.Skipped;
                    reason = ReportReasonCodes.Skipped;
                }
                else if (!double.IsFinite(value))
                {
                    status = ReportItemStatus.Invalid;
                    reason = ReportReasonCodes.InvalidData;
                }
                else if (value < lo)
                {
                    status = ReportItemStatus.Fail;
                    reason = ReportReasonCodes.OutOfLowerLimit;
                }
                else if (value > hi)
                {
                    status = ReportItemStatus.Fail;
                    reason = ReportReasonCodes.OutOfUpperLimit;
                }
                else
                {
                    status = ReportItemStatus.Pass;
                }

                items.Add(new ReportStepItem(
                    key,
                    label,
                    value.ToString("0.###", CultureInfo.InvariantCulture),
                    unit,
                    judged ? lo.ToString("0.###", CultureInfo.InvariantCulture) : null,
                    judged ? hi.ToString("0.###", CultureInfo.InvariantCulture) : null,
                    status,
                    reason));
            }

            switch (step)
            {
                case TestSteps.Open:
                    Add(JudgeItemKeys.Flow, texts.ItemFlow, record.TestQ, record.Unit, limit.QLo, limit.QHi);
                    Add(JudgeItemKeys.Power, texts.ItemPower, record.TestOpenPower, texts.UnitWatt, limit.PowerLo, limit.PowerHi);
                    Add(JudgeItemKeys.Current, texts.ItemCurrent, record.TestOpenCurrent, texts.UnitAmp, limit.CurLo, limit.CurHi);
                    Add(JudgeItemKeys.Vacuum, texts.ItemVacuum, record.TestOpenVac, texts.UnitKpa, limit.VacLo, limit.VacHi);
                    Add(JudgeItemKeys.InletPower, texts.ItemP2, record.TestOpenP2, texts.UnitWatt, limit.P2Lo, limit.P2Hi);
                    Add(JudgeItemKeys.InletEfficiency, texts.ItemEfficiency, record.TestOpenEta, texts.UnitPercent, limit.EfficLo, limit.EfficHi);
                    break;
                case TestSteps.Eta1:
                    Add(JudgeItemKeys.InletPower, texts.ItemP2, record.TestP2, texts.UnitWatt, limit.P2Lo, limit.P2Hi);
                    Add(JudgeItemKeys.InletEfficiency, texts.ItemEfficiency, record.TestEta, texts.UnitPercent, limit.EfficLo, limit.EfficHi);
                    Add(JudgeItemKeys.Power, texts.ItemPower, record.TestPow1, texts.UnitWatt, limit.PowerLo, limit.PowerHi);
                    Add(JudgeItemKeys.Current, texts.ItemCurrent, record.TestCur1, texts.UnitAmp, limit.CurLo, limit.CurHi);
                    Add(JudgeItemKeys.Flow, texts.ItemFlow, record.TestQ1, record.Unit, limit.QLo, limit.QHi);
                    Add(JudgeItemKeys.Vacuum, texts.ItemVacuum, record.TestVacuum1, texts.UnitKpa, limit.VacLo, limit.VacHi);
                    break;
                case TestSteps.Eta2:
                    Add(JudgeItemKeys.InletPower, texts.ItemP2, record.TestP22, texts.UnitWatt, limit.P2Lo, limit.P2Hi);
                    Add(JudgeItemKeys.InletEfficiency, texts.ItemEfficiency, record.TestEta2, texts.UnitPercent, limit.EfficLo, limit.EfficHi);
                    Add(JudgeItemKeys.Power, texts.ItemPower, record.TestPow2, texts.UnitWatt, limit.PowerLo, limit.PowerHi);
                    Add(JudgeItemKeys.Current, texts.ItemCurrent, record.TestCur2, texts.UnitAmp, limit.CurLo, limit.CurHi);
                    Add(JudgeItemKeys.Flow, texts.ItemFlow, record.TestQ2, record.Unit, limit.QLo, limit.QHi);
                    Add(JudgeItemKeys.Vacuum, texts.ItemVacuum, record.TestVacuum2, texts.UnitKpa, limit.VacLo, limit.VacHi);
                    break;
                case TestSteps.Eta3:
                    Add(JudgeItemKeys.InletPower, texts.ItemP2, record.TestP3, texts.UnitWatt, limit.P2Lo, limit.P2Hi);
                    Add(JudgeItemKeys.InletEfficiency, texts.ItemEfficiency, record.TestEta3, texts.UnitPercent, limit.EfficLo, limit.EfficHi);
                    Add(JudgeItemKeys.Power, texts.ItemPower, record.TestPow3, texts.UnitWatt, limit.PowerLo, limit.PowerHi);
                    Add(JudgeItemKeys.Current, texts.ItemCurrent, record.TestCur3, texts.UnitAmp, limit.CurLo, limit.CurHi);
                    Add(JudgeItemKeys.Flow, texts.ItemFlow, record.TestQ3, record.Unit, limit.QLo, limit.QHi);
                    Add(JudgeItemKeys.Vacuum, texts.ItemVacuum, record.TestVacuum3, texts.UnitKpa, limit.VacLo, limit.VacHi);
                    break;
                case TestSteps.Vac:
                    Add(JudgeItemKeys.Vacuum, texts.ItemVacuum, record.TestVacuum, texts.UnitKpa, limit.VacLo, limit.VacHi);
                    Add(JudgeItemKeys.Power, texts.ItemVacPower, record.TestVacPower, texts.UnitWatt, limit.PowerLo, limit.PowerHi);
                    Add(JudgeItemKeys.Current, texts.ItemVacCurrent, record.TestVacCurrent, texts.UnitAmp, limit.CurLo, limit.CurHi);
                    Add(JudgeItemKeys.Flow, texts.ItemVacQ, record.TestVacQ, record.Unit, limit.QLo, limit.QHi);
                    Add(JudgeItemKeys.InletPower, texts.ItemVacP2, record.TestVacP2, texts.UnitWatt, limit.P2Lo, limit.P2Hi);
                    Add(JudgeItemKeys.InletEfficiency, texts.ItemVacEta, record.TestVacEta, texts.UnitPercent, limit.EfficLo, limit.EfficHi);
                    break;
            }

            if (items.Count == 0) continue;

            var status = items.Any(x => x.Status == ReportItemStatus.Fail)
                ? ReportItemStatus.Fail
                : items.Any(x => x.Status is ReportItemStatus.Pass or ReportItemStatus.Uncertain)
                    ? ReportItemStatus.Pass
                    : ReportItemStatus.Skipped;
            results.Add(new ReportStepResult(step, texts.StepName(step), items, status));
        }

        return results;
    }

    private static IReadOnlyList<ReportNgReason> BuildNgReasons(
        IReadOnlyList<ReportStepResult> stepResults,
        TestReportData? legacy,
        ReportTexts texts)
    {
        var reasons = new List<ReportNgReason>();
        foreach (var step in stepResults)
        {
            foreach (var item in step.Items.Where(x => x.Status == ReportItemStatus.Fail))
            {
                string detail = $"{item.Label} {item.MeasuredValue}{item.Unit} ({item.LimitsText})";
                reasons.Add(new ReportNgReason(
                    step.StepName,
                    item.Label,
                    item.ReasonCode ?? ReportReasonCodes.InvalidData,
                    detail));
            }
        }

        if (reasons.Count == 0 && legacy != null)
        {
            foreach (string item in legacy.NgItems)
                reasons.Add(new ReportNgReason(string.Empty, item, ReportReasonCodes.InvalidData, item));
        }

        return reasons;
    }

    private static string BuildNgSummary(TestRecord record, ReportTexts texts)
    {
        if (string.Equals(record.TestValue, "OK", StringComparison.OrdinalIgnoreCase)) return string.Empty;
        if (!string.IsNullOrWhiteSpace(record.ReasonCode))
            return record.ReasonCode;
        return texts.NgPrefix.TrimEnd(' ', '：', ':');
    }

    private static IReadOnlyList<ReportSamplePoint> ParseSamplePoints(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<ReportSamplePoint>();
        try
        {
            return JsonSerializer.Deserialize<List<ReportSamplePoint>>(json) ?? new List<ReportSamplePoint>();
        }
        catch (JsonException)
        {
            return Array.Empty<ReportSamplePoint>();
        }
    }

    private static ReportBatchSummary BuildBatchSummary(
        IReadOnlyList<TestRecord> records,
        ReportRequest request)
    {
        int total = records.Count;
        int pass = records.Count(x => string.Equals(x.TestValue, "OK", StringComparison.OrdinalIgnoreCase));
        int fail = total - pass;
        double yield = total == 0 ? 0 : Math.Round(pass * 100.0 / total, 2);
        return new ReportBatchSummary(
            total,
            pass,
            fail,
            yield,
            request.From.Date,
            request.To.Date,
            string.IsNullOrWhiteSpace(request.ModelName) ? "—" : request.ModelName,
            request.BatchNo ?? string.Empty,
            records.OrderByDescending(x => x.AddTime)
                .Take(200)
                .Select(x => new ReportProductRow(
                    x.Sn, x.ModelName, x.LineNum, x.AddTime, x.TestValue,
                    string.IsNullOrWhiteSpace(x.OperatorDisplayName) ? x.OperatorUserName : x.OperatorDisplayName,
                    string.IsNullOrWhiteSpace(x.ReasonCode) ? string.Empty : x.ReasonCode))
                .ToList());
    }

    private ReportStatisticsSummary BuildStatistics(
        IReadOnlyList<TestRecord> records,
        ReportRequest request,
        ReportTexts texts)
    {
        var values = new Dictionary<string, (List<double> Values, string Unit, double Lo, double Hi, string Label)>();
        foreach (var record in records)
        {
            foreach (var item in _builder.BuildMeasuredItems(record))
            {
                if (!item.HasLimits) continue;
                if (!values.TryGetValue(item.Key, out var bucket))
                {
                    bucket = (new List<double>(), item.Unit, item.Lo, item.Hi, texts.LabelForItem(item.Key));
                    values[item.Key] = bucket;
                }
                bucket.Values.Add(item.Value);
            }
        }

        var rows = new List<ReportStatisticRow>();
        foreach (var pair in values)
        {
            var (list, unit, lo, hi, label) = pair.Value;
            if (list.Count == 0) continue;
            double mean = list.Average();
            double variance = list.Count > 1
                ? list.Sum(x => Math.Pow(x - mean, 2)) / (list.Count - 1)
                : 0;
            double sigma = Math.Sqrt(variance);
            double min = list.Min();
            double max = list.Max();
            double? cpk = sigma > 0 && hi > lo
                ? Math.Round(Math.Min((hi - mean) / (3 * sigma), (mean - lo) / (3 * sigma)), 3)
                : null;
            int pass = list.Count(x => x >= lo && x <= hi);
            rows.Add(new ReportStatisticRow(
                pair.Key, label, unit, list.Count, Math.Round(mean, 3), Math.Round(sigma, 3),
                Math.Round(min, 3), Math.Round(max, 3), Math.Round(max - min, 3),
                lo, hi, cpk, pass, list.Count - pass));
        }

        return new ReportStatisticsSummary(
            request.Sn ?? "—",
            string.IsNullOrWhiteSpace(request.ModelName) ? "—" : request.ModelName,
            records.Count,
            request.From.Date,
            request.To.Date,
            rows.OrderByDescending(x => x.SampleCount).ToList());
    }

    private static string DetermineOverallResult(
        ReportTemplateKind kind,
        IReadOnlyList<TestRecord> records,
        IReadOnlyList<ReportStepResult> steps,
        IReadOnlyList<ReportDeclaredRow>? declaredRows,
        CalibrationProfile calibration)
    {
        if (kind == ReportTemplateKind.Calibration)
        {
            return calibration.ValidUntil.HasValue && calibration.ValidUntil.Value.Date < DateTime.Today
                ? "NG"
                : "OK";
        }

        bool recordsOk = records.Count > 0 && records.All(x =>
            string.Equals(x.TestValue, "OK", StringComparison.OrdinalIgnoreCase));
        bool stepsOk = steps.All(x => x.Status != ReportItemStatus.Fail);
        bool declaredOk = declaredRows == null || declaredRows.All(x => x.Passed);
        return recordsOk && stepsOk && declaredOk ? "OK" : "NG";
    }

    private static string ResolveOperatorName(TestRecord? record, string generatedBy)
    {
        if (record == null) return generatedBy;
        if (!string.IsNullOrWhiteSpace(record.OperatorDisplayName)) return record.OperatorDisplayName;
        if (!string.IsNullOrWhiteSpace(record.OperatorUserName)) return record.OperatorUserName;
        return generatedBy;
    }

    private static string NormalizePrefix(string? prefix)
    {
        string value = (prefix ?? string.Empty).Trim().ToUpperInvariant();
        if (value.Length == 0) return "RPT";
        var chars = value.Where(ch => char.IsLetterOrDigit(ch) || ch == '-').Take(16).ToArray();
        return chars.Length == 0 ? "RPT" : new string(chars);
    }

    /// <summary>FAT/SAT 默认验收项。状态默认 Uncertain，必须由现场逐项确认后才算通过。</summary>
    public static IReadOnlyList<ReportAcceptanceRow> DefaultAcceptanceRows(ReportTemplateKind kind)
    {
        if (kind == ReportTemplateKind.SAT)
        {
            return new[]
            {
                new ReportAcceptanceRow("SAT-01", "Site power supply", "Voltage and frequency within rated range", "", ReportItemStatus.Uncertain, ""),
                new ReportAcceptanceRow("SAT-02", "Installation environment", "Temperature, humidity and pressure within specification", "", ReportItemStatus.Uncertain, ""),
                new ReportAcceptanceRow("SAT-03", "Reference sample comparison", "Deviation from factory data ≤ 2 %", "", ReportItemStatus.Uncertain, ""),
                new ReportAcceptanceRow("SAT-04", "On-site repeatability", "Range of 5 consecutive tests ≤ 3 %", "", ReportItemStatus.Uncertain, ""),
                new ReportAcceptanceRow("SAT-05", "Safety and interlock", "Emergency stop and grounding verified", "", ReportItemStatus.Uncertain, ""),
                new ReportAcceptanceRow("SAT-06", "Customer training", "Operators trained on test and maintenance", "", ReportItemStatus.Uncertain, "")
            };
        }

        return new[]
        {
            new ReportAcceptanceRow("FAT-01", "Appearance and marking", "Nameplate, device code and finish free of damage", "", ReportItemStatus.Uncertain, ""),
            new ReportAcceptanceRow("FAT-02", "Safety interlock", "Emergency stop, guards and cylinder reset verified", "", ReportItemStatus.Uncertain, ""),
            new ReportAcceptanceRow("FAT-03", "Electrical accuracy", "Voltage / current / power indication error ≤ 1 %", "", ReportItemStatus.Uncertain, ""),
            new ReportAcceptanceRow("FAT-04", "Flow repeatability", "Range of 3 tests on the same reference ≤ 2 %", "", ReportItemStatus.Uncertain, ""),
            new ReportAcceptanceRow("FAT-05", "Vacuum accuracy", "Deviation from reference gauge ≤ 1 %", "", ReportItemStatus.Uncertain, ""),
            new ReportAcceptanceRow("FAT-06", "Software functions", "Recipe, history, report and permission checks", "", ReportItemStatus.Uncertain, ""),
            new ReportAcceptanceRow("FAT-07", "Report and traceability", "All report fields complete and report number unique", "", ReportItemStatus.Uncertain, "")
        };
    }
}