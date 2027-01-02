using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 质量统计 / SPC 的「受监控测量项」口径：
/// · 新快照（含分步限值）：取 BuildMeasuredItems 中有效、已实测、且当时参与判定（HasLimits）的全部项，
///   覆盖全开/效率各孔位/全闭及其派生量，不再固定 6 项；
/// · 老快照（无分步限值）：按 6 个全局限值兼容合成旧核心项，保证历史数据仍能计算能力与控制图。
/// </summary>
public static class QualityItemSnapshot
{
    public static bool IsMonitored(MeasuredItem item)
        => item.IsValidData
           && item.MeasurementStatus == MeasurementStatus.Measured
           && double.IsFinite(item.Value)
           && item.HasLimits;

    public static IReadOnlyDictionary<string, MeasuredItem> BuildMonitoredItemMap(
        TestRecord record,
        SpecSnapshot? snapshot,
        TestReportDataBuilder builder)
    {
        var result = new Dictionary<string, MeasuredItem>(StringComparer.OrdinalIgnoreCase);
        if (snapshot == null) return result;

        if (!snapshot.HasStepLimits)
        {
            AddLegacyItems(record, snapshot, result);
            return result;
        }

        foreach (var item in builder.BuildMeasuredItems(record, snapshot))
        {
            if (!IsMonitored(item)) continue;
            result[item.Key] = item with { Unit = UnitFor(item.Key, snapshot, item.Unit) };
        }
        return result;
    }

    /// <summary>按测量项键与快照统一单位（与报告/质量页历史口径一致）。</summary>
    public static string UnitFor(string itemKey, SpecSnapshot? snapshot, string? fallback = null)
    {
        string vacuumUnit = snapshot != null
            ? TestStandardCatalog.VacuumUnitLabel(TestStandardCatalog.Parse(snapshot.Standard))
            : "kPa";
        string flowUnit = !string.IsNullOrWhiteSpace(snapshot?.FlowUnit)
            ? snapshot!.FlowUnit
            : (string.IsNullOrWhiteSpace(fallback) ? "L/s" : fallback!);

        return itemKey switch
        {
            QualityStatisticsKeys.ItemFlow or QualityStatisticsKeys.ItemVacQ => flowUnit,
            QualityStatisticsKeys.ItemPower
                or QualityStatisticsKeys.ItemP2
                or QualityStatisticsKeys.ItemOpenP2
                or QualityStatisticsKeys.ItemVacPower
                or QualityStatisticsKeys.ItemVacP2 => "W",
            QualityStatisticsKeys.ItemCurrent
                or QualityStatisticsKeys.ItemVacCurrent => "A",
            QualityStatisticsKeys.ItemEfficiency
                or QualityStatisticsKeys.ItemOpenEta
                or QualityStatisticsKeys.ItemVacEta => "%",
            QualityStatisticsKeys.ItemVacuum
                or QualityStatisticsKeys.ItemOpenVacuum => vacuumUnit,
            QualityStatisticsKeys.ItemAirWatts => "AW",
            _ => fallback ?? string.Empty
        };
    }

    private static void AddLegacyItems(
        TestRecord record,
        SpecSnapshot snapshot,
        Dictionary<string, MeasuredItem> target)
    {
        void Add(string key, double value, string unit, double lo, double hi)
        {
            if (!double.IsFinite(value)) return;
            target[key] = new MeasuredItem(
                key,
                value,
                UnitFor(key, snapshot, unit),
                lo,
                hi,
                HasLimits: true,
                Status: JudgementStatus.NotTested,
                IsValidData: true,
                MeasurementStatus: MeasurementStatus.Measured);
        }

        if (snapshot.HasStep(TestSteps.Open))
        {
            Add(QualityStatisticsKeys.ItemFlow, record.TestQ, record.Unit, snapshot.QLo, snapshot.QHi);
            Add(QualityStatisticsKeys.ItemPower, record.TestOpenPower, "W", snapshot.OpenPowerLo, snapshot.OpenPowerHi);
            Add(QualityStatisticsKeys.ItemCurrent, record.TestOpenCurrent, "A", snapshot.OpenCurrentLo, snapshot.OpenCurrentHi);
        }

        if (snapshot.HasStep(TestSteps.Eta1) || snapshot.HasStep(TestSteps.Eta2) || snapshot.HasStep(TestSteps.Eta3))
        {
            Add(QualityStatisticsKeys.ItemP2, record.ExportP, "W", snapshot.P2Lo, snapshot.P2Hi);
            double? eta = EfficiencyValue.Of(record);
            if (eta.HasValue)
                Add(QualityStatisticsKeys.ItemEfficiency, eta.Value, "%", snapshot.EtaLo, snapshot.EtaHi);
        }

        if (snapshot.HasStep(TestSteps.Vac))
            Add(QualityStatisticsKeys.ItemVacuum, record.TestVacuum, "kPa", snapshot.VacuumLo, snapshot.VacuumHi);
    }
}
