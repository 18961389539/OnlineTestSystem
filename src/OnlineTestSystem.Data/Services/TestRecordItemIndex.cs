using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 把「一条记录包含哪些测量项、其中哪些判为 NG」压成位掩码写入 testrecord，
/// 让历史查询/质量下钻的测量项筛选直接在 SQL 中完成，而不是把候选记录整批拉进内存再逐条解析 JSON。
/// 位序必须与 <see cref="TestReportDataBuilder.BuildMeasuredItems(TestRecord)"/> 产出的 Key 完全一致；
/// 新增测量项时只需在此追加（uint? 目前 15 项，int 有 31 位余量）。
/// </summary>
public static class TestRecordItemIndex
{
    private static readonly string[] Keys =
    {
        "Q", "OpenPower", "OpenCurrent", "OpenVacuum", "OpenP2", "OpenEta",
        "P2", "Eta", "AirWatts",
        "Vacuum", "VacPower", "VacCurrent", "VacQ", "VacP2", "VacEta"
    };

    /// <summary>未知项返回 0（任何记录都不会命中），与「记录不包含该项」语义一致。</summary>
    public static int BitOf(string key)
    {
        int index = Array.IndexOf(Keys, key);
        return index >= 0 ? 1 << index : 0;
    }

    /// <summary>
    /// 按记录当前的快照与测量值重算并写回派生索引列（规格版本键 + 两项位掩码）。
    /// 调用后需由 EF 保存这些列；失败时不要吞异常，宁可保存失败也不能写入与内容不符的索引。
    /// </summary>
    public static void ApplyTo(TestRecord record)
    {
        var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
        record.SpecVersionKey = snapshot == null
            ? null
            : QualityStatisticsService.SnapshotKey(snapshot);

        int measuredMask = 0;
        int ngMask = 0;
        foreach (var item in new TestReportDataBuilder().BuildMeasuredItems(record, snapshot))
        {
            int bit = BitOf(item.Key);
            if (bit == 0) continue;
            measuredMask |= bit;
            if (item.Status == JudgementStatus.Ng) ngMask |= bit;
        }
        record.MeasuredItemMask = measuredMask;
        record.NgItemMask = ngMask;
    }
}
