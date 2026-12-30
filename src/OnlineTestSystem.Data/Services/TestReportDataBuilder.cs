using System.Globalization;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 把一条测试记录翻译成报告数据。优先使用记录内的规格快照；
/// 旧记录没有快照时回退到当前机型（报告里会明确标注口径，避免把今天的限值说成当时的）。
/// </summary>
public sealed class TestReportDataBuilder
{
    public TestReportData Build(
        TestRecord record,
        VacuumModelSetting? fallbackModel,
        ReportTexts texts,
        string softwareVersion = "")
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        bool limitsFromSnapshot = snapshot != null;
        var standard = TestStandardCatalog.Parse(snapshot?.Standard ?? record.Standard);
        string vacuumUnit = TestStandardCatalog.VacuumUnitLabel(standard);

        var items = BuildMeasuredItems(record, fallbackModel);

        var rows = items
            .Select(item => new ReportRow(
                item.Key,
                LabelFor(item.Key, texts),
                item.Value.ToString(FormatFor(item.Key), CultureInfo.InvariantCulture),
                UnitFor(item.Key, item.Unit, record.Unit, vacuumUnit, texts),
                item.HasLimits ? item.Lo.ToString("0.###", CultureInfo.InvariantCulture) : null,
                item.HasLimits ? item.Hi.ToString("0.###", CultureInfo.InvariantCulture) : null,
                item.Status))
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
            LimitsFromSnapshot: limitsFromSnapshot,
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
            DeclaredInJudgement: declaredInJudgement);
    }

    /// <summary>
    /// 欧标生态设计申报值核查：输入功率不得高于申报值 + 容差，吸入功率/效率不得低于申报值 - 容差。
    /// 配方未配置任何申报值时返回 null（报告不出该节）。
    /// </summary>
    private static IReadOnlyList<ReportDeclaredRow>? BuildDeclaredRows(SpecSnapshot? snapshot, TestRecord record)
    {
        if (snapshot == null) return null;

        var results = DeclaredValueVerifier.Verify(
            snapshot.DeclaredInputPowerW ?? 0,
            snapshot.DeclaredSuctionPowerW ?? 0,
            snapshot.DeclaredEfficiencyPct ?? 0,
            snapshot.DeclaredVerificationTolerancePct ?? DeclaredValueVerifier.DefaultTolerancePct,
            record.TestOpenPower,
            record.ExportP,
            ParseOrZero(record.ExportEta));
        if (results.Count == 0) return null;

        return results
            .Select(r => new ReportDeclaredRow(
                r.Key,
                r.Measured.ToString("0.##", CultureInfo.InvariantCulture),
                r.Declared.ToString("0.##", CultureInfo.InvariantCulture),
                r.Key switch
                {
                    DeclaredValueVerifier.InputPowerKey =>
                        $"≤ {r.Allowed.ToString("0.##", CultureInfo.InvariantCulture)} W",
                    DeclaredValueVerifier.EfficiencyKey =>
                        $"≥ {r.Allowed.ToString("0.##", CultureInfo.InvariantCulture)} %",
                    _ => $"≥ {r.Allowed.ToString("0.##", CultureInfo.InvariantCulture)} W"
                },
                r.Passed))
            .ToList();
    }

    /// <summary>把供电快照压成一行报告文案；老记录没有供电快照时返回 null（报告不显示该行）。</summary>
    private static string? BuildSupplySummary(SupplySnapshot? supply, ReportTexts texts)
    {
        if (supply == null) return null;
        if (string.Equals(supply.Mode, "Relay", StringComparison.OrdinalIgnoreCase))
            return $"{supply.Device} ({texts.SupplyRelay})";

        string text = $"{supply.Device} {supply.SetVoltage:0.##} V / {supply.SetFrequencyHz:0.##} Hz / {supply.SetCurrentLimitA:0.##} A";
        if (supply.MaxVoltageDeviationPct.HasValue)
            text += $", {texts.SupplyMaxVoltageDeviation} {supply.MaxVoltageDeviationPct.Value:0.##}%";
        if (supply.MaxFrequencyDeviationPct.HasValue)
            text += $", {texts.SupplyMaxFrequencyDeviation} {supply.MaxFrequencyDeviationPct.Value:0.##}%";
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
    /// 按「记录内的规格快照 → 当前同名机型 → 无限值」的顺序解析限值，
    /// 并只返回本次启用了的测量项。报告排版与质量统计共用这一份结果。
    /// </summary>
    public IReadOnlyList<MeasuredItem> BuildMeasuredItems(TestRecord record, VacuumModelSetting? fallbackModel)
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);

        Limits limits = snapshot != null
            ? Limits.From(snapshot)
            : fallbackModel != null
                ? Limits.From(fallbackModel)
                : Limits.None;

        var steps = snapshot != null ? StepsFrom(snapshot) : InferSteps(record);

        var items = new List<MeasuredItem>(12);

        if (steps.Open)
        {
            var c = CtxFor(snapshot, fallbackModel, TestSteps.Open);
            items.Add(Item("Q", record.TestQ, record.Unit, c.QLo, c.QHi, c.Judged(JudgeItemKeys.Flow)));
            items.Add(Item("OpenPower", record.TestOpenPower, "W", c.PowerLo, c.PowerHi, c.Judged(JudgeItemKeys.Power)));
            items.Add(Item("OpenCurrent", record.TestOpenCurrent, "A", c.CurLo, c.CurHi, c.Judged(JudgeItemKeys.Current)));
            // 全开阶段的派生量：只有真的测到（非 0）且当时参与判定才出行，
            // 否则老记录会凭空多出几条 0 值 NG 行。
            AddDerived(items, "OpenVacuum", record.TestOpenVac, "kPa", c, JudgeItemKeys.Vacuum);
            AddDerived(items, "OpenP2", record.TestOpenP2, "W", c, JudgeItemKeys.InletPower);
            AddDerived(items, "OpenEta", record.TestOpenEta, "%", c, JudgeItemKeys.InletEfficiency);
        }

        if (steps.Eta)
        {
            items.Add(Item("P2", record.ExportP, "W", limits.P2Lo, limits.P2Hi, limits.HasAny));
            items.Add(Item("Eta", ParseOrZero(record.ExportEta), "%", limits.EtaLo, limits.EtaHi, limits.HasAny));
        }

        // 美标 ASTM F558：额外给出空气瓦特（CFM × inH₂O ÷ 8.5），仅当记录冻结为 US 且有值时出行
        if (record.ExportAirWatts > 0
            && TestStandardCatalog.Parse(snapshot?.Standard ?? record.Standard) == TestStandard.US)
        {
            items.Add(new MeasuredItem("AirWatts", record.ExportAirWatts, "AW", 0, 0, false, JudgementStatus.NotTested));
        }

        if (steps.Vac)
        {
            var c = CtxFor(snapshot, fallbackModel, TestSteps.Vac);
            items.Add(Item("Vacuum", record.TestVacuum, "kPa", c.VacLo, c.VacHi, c.Judged(JudgeItemKeys.Vacuum)));
            AddDerived(items, "VacPower", record.TestVacPower, "W", c, JudgeItemKeys.Power);
            AddDerived(items, "VacCurrent", record.TestVacCurrent, "A", c, JudgeItemKeys.Current);
            AddDerived(items, "VacQ", record.TestVacQ, record.Unit, c, JudgeItemKeys.Flow);
            AddDerived(items, "VacP2", record.TestVacP2, "W", c, JudgeItemKeys.InletPower);
            AddDerived(items, "VacEta", record.TestVacEta, "%", c, JudgeItemKeys.InletEfficiency);
        }

        return items;
    }

    /// <summary>
    /// 派生量行：值为 0 视为「该记录没有这一项」（老记录、或当时未勾选判定），
    /// 直接跳过而不是拿 0 去撞限值 —— 否则历史报告会凭空多出一堆 NG。
    /// </summary>
    private static void AddDerived(
        List<MeasuredItem> items, string key, double value, string unit, StepCtx ctx, string itemKey)
    {
        if (value == 0) return;
        var (lo, hi) = ctx.RangeOf(itemKey);
        items.Add(Item(key, value, unit, lo, hi, ctx.Judged(itemKey)));
    }

    /// <summary>
    /// 单个步骤的限值与判定开关。优先用记录冻结的分步快照，
    /// 老记录没有分步快照时退回当前配方的同名步骤（报告会标注口径）。
    /// </summary>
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

        /// <summary>由调用方注入的判定开关（快照或配方）。</summary>
        public Func<string, bool>? DefaultJudged { get; init; }
    }

    private static StepCtx CtxFor(SpecSnapshot? snapshot, VacuumModelSetting? model, string step)
    {
        var frozen = snapshot?.StepLimit(step);
        if (frozen != null)
        {
            return new StepCtx(
                frozen.PowerLo, frozen.PowerHi, frozen.CurLo, frozen.CurHi,
                frozen.QLo, frozen.QHi, frozen.VacLo, frozen.VacHi,
                frozen.P2Lo, frozen.P2Hi, frozen.EfficLo, frozen.EfficHi,
                true, step)
            {
                DefaultJudged = frozen.IsJudged
            };
        }

        if (model != null)
        {
            var live = model.GetStepLimit(step);
            return new StepCtx(
                live.PowerLo, live.PowerHi, live.CurLo, live.CurHi,
                live.QLo, live.QHi, live.VacLo, live.VacHi,
                live.P2Lo, live.P2Hi, live.EfficLo, live.EfficHi,
                true, step)
            {
                DefaultJudged = live.IsJudged
            };
        }

        return StepCtx.None(step);
    }

    private static MeasuredItem Item(string key, double value, string unit, double lo, double hi, bool hasLimits)
        => new(
            key,
            value,
            unit,
            lo,
            hi,
            hasLimits,
            hasLimits ? AirParaCalculator.JudgeRange(value, lo, hi) : JudgementStatus.NotTested);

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

    private static double ParseOrZero(string? text)
        => double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out double value) ? value : 0;

    private static (bool Open, bool Eta, bool Vac) StepsFrom(SpecSnapshot snapshot)
        => (snapshot.HasStep("Open"),
            snapshot.HasStep("Eta1") || snapshot.HasStep("Eta2") || snapshot.HasStep("Eta3"),
            snapshot.HasStep("Vac"));

    /// <summary>旧记录没有快照，只能按哪些项有非零值反推启用了哪些步骤。</summary>
    private static (bool Open, bool Eta, bool Vac) InferSteps(TestRecord record)
    {
        bool open = record.TestQ != 0 || record.TestOpenPower != 0 || record.TestOpenCurrent != 0;
        bool eta = record.ExportP != 0 || record.TestP2 != 0 || record.TestEta != 0 || record.TestEta2 != 0 || record.TestEta3 != 0;
        bool vac = record.TestVacuum != 0;
        if (!open && !eta && !vac) open = true;
        return (open, eta, vac);
    }

    private readonly record struct Limits(
        double QLo, double QHi,
        double OpenPowerLo, double OpenPowerHi,
        double OpenCurrentLo, double OpenCurrentHi,
        double P2Lo, double P2Hi,
        double EtaLo, double EtaHi,
        double VacuumLo, double VacuumHi,
        bool HasAny)
    {
        public static Limits None => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false);

        public static Limits From(SpecSnapshot s) => new(
            s.QLo, s.QHi, s.OpenPowerLo, s.OpenPowerHi, s.OpenCurrentLo, s.OpenCurrentHi,
            s.P2Lo, s.P2Hi, s.EtaLo, s.EtaHi, s.VacuumLo, s.VacuumHi, true);

        public static Limits From(VacuumModelSetting m) => new(
            m.QLo, m.QHi, m.OpenPowerLo, m.OpenPowerHi, m.OpenCurLo, m.OpenCurHi,
            m.P2Lo, m.P2Hi, m.EfficLo, m.EfficHi, m.VacuumLo, m.VacuumHi, true);
    }
}
