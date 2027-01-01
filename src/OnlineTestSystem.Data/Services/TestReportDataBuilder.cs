using System.Globalization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 把一条测试记录翻译成报告数据。限值与步骤全部取自记录内的规格快照，
/// 保证历史报告还原的是测试当时的判定依据。
/// </summary>
public sealed class TestReportDataBuilder
{
    public TestReportData Build(
        TestRecord record,
        ReportTexts texts,
        string softwareVersion = "")
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        var standard = TestStandardCatalog.Parse(snapshot?.Standard ?? record.Standard);
        string vacuumUnit = TestStandardCatalog.VacuumUnitLabel(standard);

        var items = BuildMeasuredItems(record);

        var rows = items
            .Select(item =>
            {
                string unit = UnitFor(item.Key, item.Unit, record.Unit, vacuumUnit, texts);
                var measurement = new ReportMeasurement(
                    item.MeasurementStatus == MeasurementStatus.Measured && item.IsValidData && double.IsFinite(item.Value)
                        ? item.Value
                        : null,
                    unit,
                    item.IsValidData ? item.MeasurementStatus : MeasurementStatus.Invalid,
                    item.ErrorCode);
                return new ReportRow(
                    item.Key,
                    LabelFor(item.Key, texts),
                    measurement.Display(FormatFor(item.Key)),
                    unit,
                    item.HasLimits ? item.Lo.ToString("0.###", CultureInfo.InvariantCulture) : null,
                    item.HasLimits ? item.Hi.ToString("0.###", CultureInfo.InvariantCulture) : null,
                    item.Status)
                {
                    Measurement = measurement
                };
            })
            .ToList();

        bool declaredInJudgement = snapshot?.DeclaredValuesParticipateInJudgement == true;
        var declaredRows = BuildDeclaredRows(snapshot, record);

        var ngItems = rows
            .Where(x => x.Status == JudgementStatus.Ng)
            .Select(x => $"{x.Label} {x.Value}{x.Unit} ({x.RangeText})")
            .ToList();
        // 申报值参与判定时，把超差的申报项也列入结论 NG 明细，
        // 否则会出现 Result=NG 但结论写着“全部在限值内”的自相矛盾。
        if (declaredInJudgement && declaredRows != null)
        {
            foreach (var item in declaredRows.Where(x => !x.Passed))
            {
                ngItems.Add(
                    $"{texts.DeclaredLabel(item.Key)} {item.Measured} " +
                    $"({texts.DeclaredValue} {item.Declared}, {texts.DeclaredAllowed} {item.Allowed})");
            }
        }

        bool envNonZero = record.EnvTempC != 0 || record.EnvHumiRh != 0 || record.EnvPressureKpa != 0;
        bool envDefaultOrInvalid = string.Equals(snapshot?.EnvironmentSource, "Default", StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(snapshot?.EnvironmentSource, "Invalid", StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(snapshot?.EnvironmentQuality, nameof(EnvironmentDataQuality.Default), StringComparison.OrdinalIgnoreCase)
                                   || string.Equals(snapshot?.EnvironmentQuality, nameof(EnvironmentDataQuality.Invalid), StringComparison.OrdinalIgnoreCase);
        bool hasEnv = envNonZero && !envDefaultOrInvalid;
        var environment = BuildEnvironmentInfo(record, snapshot, texts);
        var verdict = BuildVerdictInfo(snapshot, record, texts);

        return new TestReportData(
            ReportNo: record.RecId,
            Sn: record.Sn,
            ModelName: record.ModelName,
            LineNum: record.LineNum,
            TestTime: record.AddTime,
            Result: record.TestValue,
            FlowUnit: record.Unit,
            EnvTempC: hasEnv ? record.EnvTempC : null,
            EnvHumiRh: hasEnv ? record.EnvHumiRh : null,
            EnvPressureKpa: hasEnv ? record.EnvPressureKpa : null,
            CalibrationProfile: string.IsNullOrWhiteSpace(snapshot?.CalibrationProfile) ? null : snapshot!.CalibrationProfile,
            Rows: rows,
            NgItems: ngItems,
            GeneratedAt: DateTime.Now,
            SoftwareVersion: softwareVersion,
            Standard: TestStandardCatalog.CodeOf(standard),
            StandardMethod: TestStandardCatalog.Get(standard).MethodName,
            SupplySummary: BuildSupplySummary(snapshot?.Supply, texts),
            DeclaredRows: declaredRows,
            IsBatteryProduct: snapshot?.IsBatteryProduct == true,
            RatedVoltageMin: snapshot?.RatedVoltageMin,
            RatedVoltageMax: snapshot?.RatedVoltageMax,
            TestVoltage: snapshot?.TestVoltage,
            DeclaredInJudgement: declaredInJudgement,
            Environment: environment,
            Verdict: verdict);
    }

    /// <summary>构建测试终态明细；老记录没有该字段时返回 null，报告保持旧版布局。</summary>
    private static ReportVerdictInfo? BuildVerdictInfo(SpecSnapshot? snapshot, TestRecord record, ReportTexts texts)
    {
        string verdictCode = snapshot?.TestVerdict ?? string.Empty;
        if (string.IsNullOrWhiteSpace(verdictCode)) verdictCode = record.TestVerdict;
        if (string.IsNullOrWhiteSpace(verdictCode)) return null;

        string label = verdictCode switch
        {
            nameof(TestVerdict.Passed) => texts.VerdictPassed,
            nameof(TestVerdict.Failed) => texts.VerdictFailed,
            nameof(TestVerdict.NotTested) => texts.VerdictNotTested,
            nameof(TestVerdict.Invalid) => texts.VerdictInvalid,
            nameof(TestVerdict.Incomplete) => texts.VerdictIncomplete,
            nameof(TestVerdict.EquipmentError) => texts.VerdictEquipmentError,
            _ => verdictCode
        };
        var stats = snapshot ?? new SpecSnapshot();
        string summary = $"{texts.Verdict}: {label} · "
                         + $"{texts.VerdictMetricSteps} {stats.CompletedStepCount}/{stats.PlannedStepCount} · "
                         + $"{texts.VerdictMetricJudged} {stats.ActualJudgementCount}/{stats.RequiredJudgementCount} · "
                         + $"{texts.VerdictMetricInvalid} {stats.InvalidMeasurementCount} · "
                         + $"{texts.VerdictMetricMissing} {stats.MissingJudgementCount}";

        return new ReportVerdictInfo(
            verdictCode,
            label,
            snapshot?.TestVerdictReasonCode ?? record.VerdictReasonCode,
            stats.PlannedStepCount,
            stats.CompletedStepCount,
            stats.RequiredJudgementCount,
            stats.ActualJudgementCount,
            stats.InvalidMeasurementCount,
            stats.MissingJudgementCount,
            summary);
    }

    /// <summary>
    /// 构建环境数据明细。关键要求：默认值参与计算时不能把环境数据「隐藏」，
    /// 而要明确写出「原始值 → 实际使用值、替代原因、传感器、采集时间」。
    /// 传感器断开与实际环境超限由 ReasonCode 区分。
    /// </summary>
    private static ReportEnvironmentInfo? BuildEnvironmentInfo(
        TestRecord record,
        SpecSnapshot? snapshot,
        ReportTexts texts)
    {
        bool envNonZero = record.EnvTempC != 0 || record.EnvHumiRh != 0 || record.EnvPressureKpa != 0;
        if (!envNonZero) return null;

        string quality = snapshot?.EnvironmentQuality ?? string.Empty;
        string source = snapshot?.EnvironmentSource ?? string.Empty;
        string fallbackFields = snapshot?.EnvironmentFallbackFields ?? string.Empty;
        bool usesFallback = quality is "Default" or "Mixed" or "Invalid"
                            || source is "Default" or "Mixed"
                            || !string.IsNullOrWhiteSpace(fallbackFields);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(quality)) parts.Add(quality);
        if (!string.IsNullOrWhiteSpace(snapshot?.EnvironmentReasonCode))
            parts.Add(snapshot!.EnvironmentReasonCode);
        if (usesFallback) parts.Add(texts.EnvironmentFallbackUsed);

        string raw = $"{texts.EnvironmentRaw}: "
                     + $"T {FormatRaw(snapshot?.EnvironmentRawTempC, "0.0", "°C")} / "
                     + $"H {FormatRaw(snapshot?.EnvironmentRawHumidityRh, "0.0", "%RH")} / "
                     + $"P {FormatRaw(snapshot?.EnvironmentRawPressureKpa, "0.0", "kPa")}";
        string used = $"{texts.EnvironmentUsed}: "
                      + $"T {record.EnvTempC:0.0} °C / H {record.EnvHumiRh:0.0} %RH / P {record.EnvPressureKpa:0.0} kPa";
        parts.Add(raw);
        parts.Add(used);

        if (!string.IsNullOrWhiteSpace(snapshot?.EnvironmentSensorId))
            parts.Add($"{texts.EnvironmentSensor}: {snapshot.EnvironmentSensorId}");
        if (snapshot?.EnvironmentSampledAt is DateTimeOffset sampledAt)
            parts.Add($"{texts.EnvironmentSampledAt}: {sampledAt:yyyy-MM-dd HH:mm:ss}");
        if (snapshot?.EnvironmentMeetsRequirement is bool meets)
            parts.Add(meets ? texts.EnvironmentMeetsRecipe : texts.EnvironmentDoesNotMeetRecipe);

        return new ReportEnvironmentInfo(
            record.EnvTempC,
            record.EnvHumiRh,
            record.EnvPressureKpa,
            snapshot?.EnvironmentRawTempC,
            snapshot?.EnvironmentRawHumidityRh,
            snapshot?.EnvironmentRawPressureKpa,
            quality,
            source,
            snapshot?.EnvironmentPolicy,
            snapshot?.EnvironmentRequirement,
            snapshot?.EnvironmentReasonCode,
            snapshot?.EnvironmentSensorId,
            snapshot?.EnvironmentSampledAt,
            usesFallback,
            snapshot?.EnvironmentMeetsRequirement,
            string.Join(" · ", parts));
    }

    private static string FormatRaw(double? value, string format, string unit)
        => value.HasValue
            ? value.Value.ToString(format, CultureInfo.InvariantCulture) + " " + unit
            : "—";

    /// <summary>
    /// 欧标生态设计申报值核查：输入功率不得高于申报值 + 容差，吸入功率/效率不得低于申报值 - 容差。
    /// 配方未配置任何申报值时返回 null（报告不出该节）。
    /// </summary>
    private static IReadOnlyList<ReportDeclaredRow>? BuildDeclaredRows(SpecSnapshot? snapshot, TestRecord record)
    {
        if (snapshot == null) return null;

        double? measuredEta = EfficiencyValue.Of(record);
        var results = DeclaredValueVerifier.Verify(
            snapshot.DeclaredInputPowerW ?? 0,
            snapshot.DeclaredSuctionPowerW ?? 0,
            snapshot.DeclaredEfficiencyPct ?? 0,
            snapshot.DeclaredVerificationTolerancePct ?? DeclaredValueVerifier.DefaultTolerancePct,
            record.TestOpenPower,
            record.ExportP,
            measuredEta ?? double.NaN);
        if (results.Count == 0) return null;

        return results
            .Select(r =>
            {
                // 效率数据无效时显示「—」并判不通过，绝不把 0 伪装成实测值。
                bool valid = r.Key != DeclaredValueVerifier.EfficiencyKey || measuredEta.HasValue;
                return new ReportDeclaredRow(
                    r.Key,
                    valid ? r.Measured.ToString("0.##", CultureInfo.InvariantCulture) : "—",
                    r.Declared.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Key switch
                    {
                        DeclaredValueVerifier.InputPowerKey =>
                            $"≤ {r.Allowed.ToString("0.##", CultureInfo.InvariantCulture)} W",
                        DeclaredValueVerifier.EfficiencyKey =>
                            $"≥ {r.Allowed.ToString("0.##", CultureInfo.InvariantCulture)} %",
                        _ => $"≥ {r.Allowed.ToString("0.##", CultureInfo.InvariantCulture)} W"
                    },
                    valid && r.Passed);
            })
            .ToList();
    }

    /// <summary>把供电快照压成一行报告文案；没有供电快照时返回 null。</summary>
    private static string? BuildSupplySummary(SupplySnapshot? supply, ReportTexts texts)
    {
        if (supply == null) return null;

        // 报告文本中的数值一律 InvariantCulture，避免德语区域把 220.0 写成 220,0。
        static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        // 供电类型与主界面、引擎同源：快照里冻结的是本次实际生效的供电类型
        // （电池产品恒为直流）。历史记录没有该字段时保持旧文案，不臆造。
        string type = supply.SupplyType switch
        {
            nameof(PowerSupplyType.Ac) => texts.SupplyTypeAc,
            nameof(PowerSupplyType.Dc) => texts.SupplyTypeDc,
            _ => string.Empty
        };

        // 继电器直供没有程控限流，快照里虽有配方限流值也不写进报告供电条件。
        bool relaySupply = string.Equals(supply.Mode, "Relay", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(supply.Device, "Relay", StringComparison.OrdinalIgnoreCase);
        string currentText = !relaySupply && supply.SetCurrentLimitA > 0
            ? $" / {Num(supply.SetCurrentLimitA)} A"
            : string.Empty;
        string text = string.IsNullOrWhiteSpace(type)
            ? $"{supply.Device} {Num(supply.SetVoltage)} V / {Num(supply.SetFrequencyHz)} Hz{currentText}"
            : $"{supply.Device} ({type}) {Num(supply.SetVoltage)} V / {Num(supply.SetFrequencyHz)} Hz{currentText}";
        if (supply.MaxVoltageDeviationPct.HasValue)
            text += $", {texts.SupplyMaxVoltageDeviation} {Num(supply.MaxVoltageDeviationPct.Value)}%";
        if (supply.MaxFrequencyDeviationPct.HasValue)
            text += $", {texts.SupplyMaxFrequencyDeviation} {Num(supply.MaxFrequencyDeviationPct.Value)}%";
        if (supply.WithinTolerance.HasValue)
            text += supply.WithinTolerance.Value
                ? $" ({texts.SupplyWithinTolerance})"
                : $" ({texts.SupplyOutOfTolerance})";
        if (supply.BatterySubstitute)
            text += $" ({texts.SupplyBatterySubstitute})";
        if (!string.IsNullOrWhiteSpace(supply.SerialNumber))
            text += $", {texts.SupplySerialNumber} {supply.SerialNumber}";
        return text;
    }

    /// <summary>
    /// 按记录内的规格快照解析限值，并只返回本次启用了的测量项。
    /// 报告排版与质量统计共用这一份结果。
    /// </summary>
    public IReadOnlyList<MeasuredItem> BuildMeasuredItems(TestRecord record)
        => BuildMeasuredItems(record, SpecSnapshot.TryParse(record.SpecSnapshotJson));

    /// <summary>
    /// 同 <see cref="BuildMeasuredItems(TestRecord)"/>；调用方已经解析过快照时直接传入，
    /// 避免同一条记录的 SpecSnapshotJson 被反复反序列化。
    /// </summary>
    public IReadOnlyList<MeasuredItem> BuildMeasuredItems(TestRecord record, SpecSnapshot? snapshot)
    {
        if (snapshot == null) return Array.Empty<MeasuredItem>();

        var steps = StepsFrom(snapshot);
        bool hasMeta = snapshot.HasExecutionMetadata;
        bool etaSkipped = hasMeta
                          && !(snapshot.HasExecutedStep(TestSteps.Eta1)
                               || snapshot.HasExecutedStep(TestSteps.Eta2)
                               || snapshot.HasExecutedStep(TestSteps.Eta3));
        var etaStatus = etaSkipped ? MeasurementStatus.Skipped : MeasurementStatus.Measured;

        var items = new List<MeasuredItem>(24);

        if (steps.Open)
        {
            var c = CtxFor(snapshot, TestSteps.Open);
            var status = hasMeta && !snapshot.HasExecutedStep(TestSteps.Open)
                ? MeasurementStatus.Skipped
                : MeasurementStatus.Measured;
            items.Add(Item("Q", record.TestQ, record.Unit, c.QLo, c.QHi, c.Judged(JudgeItemKeys.Flow), status));
            items.Add(Item("OpenPower", record.TestOpenPower, "W", c.PowerLo, c.PowerHi, c.Judged(JudgeItemKeys.Power), status));
            items.Add(Item("OpenCurrent", record.TestOpenCurrent, "A", c.CurLo, c.CurHi, c.Judged(JudgeItemKeys.Current), status));
            // 启用的步骤内所有指标都参与测量与报告（包括真实 0 值），不再用 0 猜测「未测试」。
            AddDerived(items, "OpenVacuum", record.TestOpenVac, "kPa", c, JudgeItemKeys.Vacuum, status);
            AddDerived(items, "OpenP2", record.TestOpenP2, "W", c, JudgeItemKeys.InletPower, status);
            AddDerived(items, "OpenEta", record.TestOpenEta, "%", c, JudgeItemKeys.InletEfficiency, status);
        }

        if (steps.Eta)
        {
            var status = etaStatus;
            items.Add(Item("P2", record.ExportP, "W", snapshot.P2Lo, snapshot.P2Hi, true, status));
            double? eta = EfficiencyValue.Of(record);
            items.Add(eta.HasValue
                ? Item("Eta", eta.Value, "%", snapshot.EtaLo, snapshot.EtaHi, true, status)
                : new MeasuredItem("Eta", double.NaN, "%", snapshot.EtaLo, snapshot.EtaHi,
                    true, JudgementStatus.NotTested, IsValidData: false,
                    MeasurementStatus: status == MeasurementStatus.Skipped ? MeasurementStatus.Skipped : MeasurementStatus.Invalid,
                    ErrorCode: "InvalidEfficiency"));
        }

        // 美标 ASTM F558：空气瓦特（CFM × inH₂O ÷ 8.5）属于效率档测量结果，0 也如实呈现。
        if (steps.Eta && TestStandardCatalog.Parse(snapshot.Standard) == TestStandard.US)
        {
            items.Add(Item("AirWatts", record.ExportAirWatts, "AW", 0, 0, false, etaStatus));
        }

        if (steps.Vac)
        {
            var c = CtxFor(snapshot, TestSteps.Vac);
            var status = hasMeta && !snapshot.HasExecutedStep(TestSteps.Vac)
                ? MeasurementStatus.Skipped
                : MeasurementStatus.Measured;
            items.Add(Item("Vacuum", record.TestVacuum, "kPa", c.VacLo, c.VacHi, c.Judged(JudgeItemKeys.Vacuum), status));
            AddDerived(items, "VacPower", record.TestVacPower, "W", c, JudgeItemKeys.Power, status);
            AddDerived(items, "VacCurrent", record.TestVacCurrent, "A", c, JudgeItemKeys.Current, status);
            AddDerived(items, "VacQ", record.TestVacQ, record.Unit, c, JudgeItemKeys.Flow, status);
            AddDerived(items, "VacP2", record.TestVacP2, "W", c, JudgeItemKeys.InletPower, status);
            AddDerived(items, "VacEta", record.TestVacEta, "%", c, JudgeItemKeys.InletEfficiency, status);
        }

        return items;
    }

    /// <summary>
    /// 构建 Excel/PDF 共用的数值对象字典（按字段 Key）。所有状态判断只读记录与冻结快照，
    /// 不读取当前配方，保证历史记录重新导出不受后续配方修改影响。
    /// </summary>
    public IReadOnlyDictionary<string, ReportMeasurement> BuildMeasurements(TestRecord record)
        => BuildMeasurements(record, SpecSnapshot.TryParse(record.SpecSnapshotJson));

    /// <summary>
    /// 使用已解析的规格快照构建测量值：批量导出时同一配方快照会被大量记录复用，
    /// 复用解析结果可显著减少重复反序列化分配。
    /// </summary>
    public IReadOnlyDictionary<string, ReportMeasurement> BuildMeasurements(
        TestRecord record, SpecSnapshot? snapshot)
    {
        var standard = TestStandardCatalog.Parse(snapshot?.Standard ?? record.Standard);
        string vacuumUnit = TestStandardCatalog.VacuumUnitLabel(standard);
        var map = new Dictionary<string, ReportMeasurement>(StringComparer.OrdinalIgnoreCase);

        bool StepEnabled(string step) => snapshot == null || snapshot.HasStep(step);
        bool EtaEnabled() => snapshot == null
                             || snapshot.HasStep(TestSteps.Eta1)
                             || snapshot.HasStep(TestSteps.Eta2)
                             || snapshot.HasStep(TestSteps.Eta3);
        bool StepExecuted(string step) => snapshot == null || !snapshot.HasExecutionMetadata || snapshot.HasExecutedStep(step);
        bool EtaExecuted() => snapshot == null || !snapshot.HasExecutionMetadata
                              || snapshot.HasExecutedStep(TestSteps.Eta1)
                              || snapshot.HasExecutedStep(TestSteps.Eta2)
                              || snapshot.HasExecutedStep(TestSteps.Eta3);

        void Add(string key, string step, double value, string unit, bool etaGroup = false, bool invalid = false, string? errorCode = null)
        {
            bool enabled = etaGroup ? EtaEnabled() : StepEnabled(step);
            bool executed = etaGroup ? EtaExecuted() : StepExecuted(step);
            MeasurementStatus status;
            if (!enabled)
            {
                status = snapshot != null && !snapshot.HasExecutionMetadata && value != 0 && !invalid
                    ? MeasurementStatus.Measured
                    : MeasurementStatus.Untested;
            }
            else if (!executed)
            {
                status = MeasurementStatus.Skipped;
            }
            else if (invalid)
            {
                status = MeasurementStatus.Invalid;
            }
            else if (!double.IsFinite(value))
            {
                status = snapshot?.TestVerdict == nameof(TestVerdict.EquipmentError)
                    ? MeasurementStatus.Error
                    : MeasurementStatus.Invalid;
            }
            else if (snapshot != null && snapshot.HasExecutionMetadata && !snapshot.HasMeasuredItem(key))
            {
                status = MeasurementStatus.Untested;
            }
            else
            {
                status = MeasurementStatus.Measured;
            }

            map[key] = new ReportMeasurement(
                status == MeasurementStatus.Measured ? value : null,
                unit,
                status,
                status == MeasurementStatus.Measured ? null : errorCode ?? (status == MeasurementStatus.Invalid && !double.IsFinite(value) ? "NonFinite" : null));
        }

        Add("Q", TestSteps.Open, record.TestQ, record.Unit);
        Add("OpenPower", TestSteps.Open, record.TestOpenPower, "W");
        Add("OpenCurrent", TestSteps.Open, record.TestOpenCurrent, "A");
        Add("OpenVacuum", TestSteps.Open, record.TestOpenVac, vacuumUnit);
        Add("OpenP2", TestSteps.Open, record.TestOpenP2, "W");
        Add("OpenEta", TestSteps.Open, record.TestOpenEta, "%");

        Add("TestP2", TestSteps.Eta1, record.TestP2, "W");
        Add("TestEta", TestSteps.Eta1, record.TestEta, "%");
        Add("Eta1Current", TestSteps.Eta1, record.TestCur1, "A");
        Add("Eta1Power", TestSteps.Eta1, record.TestPow1, "W");
        Add("Eta1Flow", TestSteps.Eta1, record.TestQ1, record.Unit);
        Add("Eta1Vacuum", TestSteps.Eta1, record.TestVacuum1, vacuumUnit);

        Add("P2", string.Empty, record.ExportP, "W", etaGroup: true);
        Add("ExportP", string.Empty, record.ExportP, "W", etaGroup: true);
        double? eta = EfficiencyValue.Of(record);
        if (eta.HasValue)
        {
            Add("Eta", string.Empty, eta.Value, "%", etaGroup: true);
        }
        else
        {
            bool enabled = EtaEnabled();
            bool executed = EtaExecuted();
            var status = !enabled ? MeasurementStatus.Untested
                : !executed ? MeasurementStatus.Skipped
                : MeasurementStatus.Invalid;
            map["Eta"] = new ReportMeasurement(null, "%", status, status == MeasurementStatus.Invalid ? "InvalidEfficiency" : null);
        }
        Add("AirWatts", string.Empty, record.ExportAirWatts, "AW", etaGroup: true);

        Add("Vacuum", TestSteps.Vac, record.TestVacuum, vacuumUnit);
        Add("VacPower", TestSteps.Vac, record.TestVacPower, "W");
        Add("VacCurrent", TestSteps.Vac, record.TestVacCurrent, "A");
        Add("VacQ", TestSteps.Vac, record.TestVacQ, record.Unit);
        Add("VacP2", TestSteps.Vac, record.TestVacP2, "W");
        Add("VacEta", TestSteps.Vac, record.TestVacEta, "%");

        return map;
    }

    /// <summary>
    /// 派生量行：启用步骤内所有指标都纳入报告（包括 0），
    /// 是否未测试/跳过由步骤启用与执行元数据决定。
    /// </summary>
    private static void AddDerived(
        List<MeasuredItem> items, string key, double value, string unit, StepCtx ctx, string itemKey,
        MeasurementStatus measurementStatus = MeasurementStatus.Measured)
    {
        var (lo, hi) = ctx.RangeOf(itemKey);
        items.Add(Item(key, value, unit, lo, hi, ctx.Judged(itemKey), measurementStatus));
    }

    /// <summary>单个步骤的限值与判定开关，全部来自记录冻结的分步快照。</summary>
    private readonly record struct StepCtx(
        double PowerLo, double PowerHi, double CurLo, double CurHi,
        double QLo, double QHi, double VacLo, double VacHi,
        double P2Lo, double P2Hi, double EfficLo, double EfficHi,
        bool HasLimits, string Step)
    {
        public static StepCtx None(string step)
            => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, step);

        public (double Lo, double Hi) RangeOf(string itemKey) => itemKey switch
        {
            JudgeItemKeys.Power => (PowerLo, PowerHi),
            JudgeItemKeys.Current => (CurLo, CurHi),
            JudgeItemKeys.Flow => (QLo, QHi),
            JudgeItemKeys.Vacuum => (VacLo, VacHi),
            JudgeItemKeys.InletPower => (P2Lo, P2Hi),
            _ => (EfficLo, EfficHi)
        };

        /// <summary>该项当时是否参与判定；没有限值来源时一律不判。</summary>
        public bool Judged(string itemKey) => HasLimits && (DefaultJudged?.Invoke(itemKey) ?? false);

        /// <summary>由调用方注入的判定开关。</summary>
        public Func<string, bool>? DefaultJudged { get; init; }
    }

    private static StepCtx CtxFor(SpecSnapshot snapshot, string step)
    {
        var frozen = snapshot.StepLimit(step);
        if (frozen == null) return StepCtx.None(step);

        return new StepCtx(
            frozen.PowerLo, frozen.PowerHi, frozen.CurLo, frozen.CurHi,
            frozen.QLo, frozen.QHi, frozen.VacLo, frozen.VacHi,
            frozen.P2Lo, frozen.P2Hi, frozen.EfficLo, frozen.EfficHi,
            true, step)
        {
            DefaultJudged = frozen.IsJudged
        };
    }

    private static MeasuredItem Item(
        string key, double value, string unit, double lo, double hi, bool hasLimits,
        MeasurementStatus measurementStatus = MeasurementStatus.Measured)
    {
        bool finite = double.IsFinite(value);
        var status = measurementStatus;
        bool valid = true;
        string? errorCode = null;
        if (status == MeasurementStatus.Measured && !finite)
        {
            status = MeasurementStatus.Invalid;
            valid = false;
            errorCode = "NonFinite";
        }
        var judgement = hasLimits && status == MeasurementStatus.Measured && finite
            ? AirParaCalculator.JudgeRange(value, lo, hi)
            : JudgementStatus.NotTested;
        return new MeasuredItem(
            key, value, unit, lo, hi, hasLimits, judgement,
            IsValidData: valid, MeasurementStatus: status, ErrorCode: errorCode);
    }

    private static string LabelFor(string key, ReportTexts texts) => key switch
    {
        "Q" => texts.ItemFlow,
        "OpenPower" => texts.ItemPower,
        "OpenCurrent" => texts.ItemCurrent,
        "P2" => texts.ItemP2,
        "Eta" => texts.ItemEfficiency,
        "Vacuum" => texts.ItemVacuum,
        "OpenVacuum" => texts.ItemOpenVacuum,
        "OpenP2" => texts.ItemOpenP2,
        "OpenEta" => texts.ItemOpenEta,
        "VacPower" => texts.ItemVacPower,
        "VacCurrent" => texts.ItemVacCurrent,
        "VacQ" => texts.ItemVacQ,
        "VacP2" => texts.ItemVacP2,
        "VacEta" => texts.ItemVacEta,
        "AirWatts" => texts.ItemAirWatts,
        _ => key
    };

    private static string UnitFor(string key, string unit, string flowUnit, string vacuumUnit, ReportTexts texts) => key switch
    {
        "Q" or "VacQ" => string.IsNullOrWhiteSpace(flowUnit) ? unit : flowUnit,
        "OpenPower" or "P2" or "OpenP2" or "VacPower" or "VacP2" => texts.UnitWatt,
        "OpenCurrent" or "VacCurrent" => texts.UnitAmp,
        "Eta" or "OpenEta" or "VacEta" => texts.UnitPercent,
        "Vacuum" or "OpenVacuum" => string.Equals(vacuumUnit, "inH2O", StringComparison.OrdinalIgnoreCase)
            ? texts.UnitInH2O
            : texts.UnitKpa,
        "AirWatts" => texts.UnitAirWatt,
        _ => unit
    };

    private static string FormatFor(string key) => key is "Q" or "VacQ" ? "0.###" : "0.##";

    private static (bool Open, bool Eta, bool Vac) StepsFrom(SpecSnapshot snapshot)
        => (snapshot.HasStep("Open"),
            snapshot.HasStep("Eta1") || snapshot.HasStep("Eta2") || snapshot.HasStep("Eta3"),
            snapshot.HasStep("Vac"));
}
