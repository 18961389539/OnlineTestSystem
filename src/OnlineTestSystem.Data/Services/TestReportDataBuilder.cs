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

        var items = BuildMeasuredItems(record, fallbackModel);

        var rows = items
            .Select(item => new ReportRow(
                item.Key,
                LabelFor(item.Key, texts),
                item.Value.ToString(FormatFor(item.Key), CultureInfo.InvariantCulture),
                UnitFor(item.Key, item.Unit, record.Unit, texts),
                item.HasLimits ? item.Lo.ToString("0.###", CultureInfo.InvariantCulture) : null,
                item.HasLimits ? item.Hi.ToString("0.###", CultureInfo.InvariantCulture) : null,
                item.Status))
            .ToList();

        var ngItems = rows
            .Where(x => x.Status == JudgementStatus.Ng)
            .Select(x => $"{x.Label} {x.Value}{x.Unit} ({x.RangeText})")
            .ToList();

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
            SoftwareVersion: softwareVersion);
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

        var items = new List<MeasuredItem>(6);

        if (steps.Open)
        {
            items.Add(Item("Q", record.TestQ, record.Unit, limits.QLo, limits.QHi, limits.HasAny));
            items.Add(Item("OpenPower", record.TestOpenPower, "W", limits.OpenPowerLo, limits.OpenPowerHi, limits.HasAny));
            items.Add(Item("OpenCurrent", record.TestOpenCurrent, "A", limits.OpenCurrentLo, limits.OpenCurrentHi, limits.HasAny));
        }

        if (steps.Eta)
        {
            items.Add(Item("P2", record.ExportP, "W", limits.P2Lo, limits.P2Hi, limits.HasAny));
            items.Add(Item("Eta", ParseOrZero(record.ExportEta), "%", limits.EtaLo, limits.EtaHi, limits.HasAny));
        }

        if (steps.Vac)
        {
            items.Add(Item("Vacuum", record.TestVacuum, "kPa", limits.VacuumLo, limits.VacuumHi, limits.HasAny));
        }

        return items;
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
        _ => key
    };

    private static string UnitFor(string key, string unit, string flowUnit, ReportTexts texts) => key switch
    {
        "Q" => string.IsNullOrWhiteSpace(flowUnit) ? unit : flowUnit,
        "OpenPower" or "P2" => texts.UnitWatt,
        "OpenCurrent" => texts.UnitAmp,
        "Eta" => texts.UnitPercent,
        "Vacuum" => texts.UnitKpa,
        _ => unit
    };

    private static string FormatFor(string key) => key == "Q" ? "0.###" : "0.##";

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
