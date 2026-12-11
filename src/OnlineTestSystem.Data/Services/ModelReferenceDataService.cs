using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>某一步某一项指标的历史实测统计。</summary>
public sealed record ReferenceStat(
    string Step,
    string Item,
    int Count,
    double Min,
    double Mean,
    double Max,
    double StdDev);

/// <summary>配方页「历史实测参考」的数据包。</summary>
public sealed record ModelReferenceReport(
    string ModelName,
    int SampleCount,
    DateTime? Oldest,
    DateTime? Newest,
    bool UnitIsLiterPerSec,
    IReadOnlyList<ReferenceStat> Stats);

/// <summary>
/// 从最近 N 台实测记录里汇总各步骤/指标的 Min/Mean/Max/σ。
/// 只做参考，不参与判定；0 一律视为「当时没有这一项」（老记录或未启用），跳过。
/// </summary>
public sealed class ModelReferenceDataService
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public ModelReferenceDataService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<ModelReferenceReport> BuildAsync(
        string modelName,
        int sampleCount = 50,
        CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var model = await db.VacuumSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.ModelName == modelName, ct);
        bool targetLiterPerSec = model?.UnitIsLiterPerSec ?? true;

        var records = await db.TestRecords.AsNoTracking()
            .Where(x => x.ModelName == modelName)
            .OrderByDescending(x => x.AddTime)
            .Take(Math.Clamp(sampleCount, 1, 500))
            .ToListAsync(ct);

        var stats = new List<ReferenceStat>();
        foreach (string step in TestSteps.All)
        {
            foreach (string item in TestSteps.ItemOrder)
            {
                var values = records
                    .Select(r => ReadValue(r, step, item, targetLiterPerSec))
                    .Where(v => v is > 0 && double.IsFinite(v.Value))
                    .Select(v => v!.Value)
                    .ToList();

                if (values.Count == 0) continue;

                double mean = values.Average();
                double variance = values.Sum(v => (v - mean) * (v - mean)) / values.Count;
                stats.Add(new ReferenceStat(
                    step,
                    item,
                    values.Count,
                    values.Min(),
                    mean,
                    values.Max(),
                    Math.Sqrt(Math.Max(0, variance))));
            }
        }

        return new ModelReferenceReport(
            modelName,
            records.Count,
            records.Count == 0 ? null : records.Min(x => x.AddTime),
            records.Count == 0 ? null : records.Max(x => x.AddTime),
            targetLiterPerSec,
            stats);
    }

    private static double? ReadValue(TestRecord r, string step, string item, bool targetLiterPerSec)
    {
        double? raw = (step, item) switch
        {
            (TestSteps.Open, JudgeItemKeys.Power) => r.TestOpenPower,
            (TestSteps.Open, JudgeItemKeys.Current) => r.TestOpenCurrent,
            (TestSteps.Open, JudgeItemKeys.Flow) => r.TestQ,
            (TestSteps.Open, JudgeItemKeys.Vacuum) => r.TestOpenVac,
            (TestSteps.Open, JudgeItemKeys.InletPower) => r.TestOpenP2,
            (TestSteps.Open, JudgeItemKeys.InletEfficiency) => r.TestOpenEta,

            (TestSteps.Eta1, JudgeItemKeys.Power) => r.TestPow1,
            (TestSteps.Eta1, JudgeItemKeys.Current) => r.TestCur1,
            (TestSteps.Eta1, JudgeItemKeys.Flow) => r.TestQ1,
            (TestSteps.Eta1, JudgeItemKeys.Vacuum) => r.TestVacuum1,
            (TestSteps.Eta1, JudgeItemKeys.InletPower) => r.TestP2,
            (TestSteps.Eta1, JudgeItemKeys.InletEfficiency) => r.TestEta,

            (TestSteps.Eta2, JudgeItemKeys.Power) => r.TestPow2,
            (TestSteps.Eta2, JudgeItemKeys.Current) => r.TestCur2,
            (TestSteps.Eta2, JudgeItemKeys.Flow) => r.TestQ2,
            (TestSteps.Eta2, JudgeItemKeys.Vacuum) => r.TestVacuum2,
            (TestSteps.Eta2, JudgeItemKeys.InletPower) => r.TestP22,
            (TestSteps.Eta2, JudgeItemKeys.InletEfficiency) => r.TestEta2,

            (TestSteps.Eta3, JudgeItemKeys.Power) => r.TestPow3,
            (TestSteps.Eta3, JudgeItemKeys.Current) => r.TestCur3,
            (TestSteps.Eta3, JudgeItemKeys.Flow) => r.TestQ3,
            (TestSteps.Eta3, JudgeItemKeys.Vacuum) => r.TestVacuum3,
            (TestSteps.Eta3, JudgeItemKeys.InletPower) => r.TestP3,
            (TestSteps.Eta3, JudgeItemKeys.InletEfficiency) => r.TestEta3,

            (TestSteps.Vac, JudgeItemKeys.Power) => r.TestVacPower,
            (TestSteps.Vac, JudgeItemKeys.Current) => r.TestVacCurrent,
            (TestSteps.Vac, JudgeItemKeys.Flow) => r.TestVacQ,
            (TestSteps.Vac, JudgeItemKeys.Vacuum) => r.TestVacuum,
            (TestSteps.Vac, JudgeItemKeys.InletPower) => r.TestVacP2,
            (TestSteps.Vac, JudgeItemKeys.InletEfficiency) => r.TestVacEta,
            _ => null
        };

        if (raw is not > 0) return raw;

        // 历史记录自带单位；参考面板统一按当前配方单位展示，避免差 16.67 倍。
        if (item == JudgeItemKeys.Flow)
        {
            bool recordLiterPerSec = !string.Equals(r.Unit, "m³/min", StringComparison.OrdinalIgnoreCase);
            if (recordLiterPerSec != targetLiterPerSec && raw is > 0)
                return targetLiterPerSec ? raw * 16.6666667 : raw * 0.06;
        }

        return raw;
    }
}
