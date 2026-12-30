using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.DataGen;

/// <summary>
/// 100 万条记录建议指标的本机实测工具。输出 P95，并标注“指定工控机实测”才具备验收效力。
///
/// 用法示例：
/// dotnet run --project tools/OnlineTestSystem.DataGen -- --days 1000 --per-day 1000 --seed 20261230 --skip-alerts --perf --db D:\temp\perf.db
/// </summary>
internal static class PerformanceBenchmark
{
    private const int WarmupRuns = 3;
    private const int MeasuredRuns = 25;

    private sealed record Case(string Name, string Target, Func<Task> Action);

    public static async Task RunAsync(IDbContextFactory<AppDbContext> factory, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        long total = await db.TestRecords.LongCountAsync(ct);
        string? sampleSn = await db.TestRecords.AsNoTracking()
            .Where(x => x.Sn != "NA" && x.Sn != "")
            .OrderByDescending(x => x.AddTime)
            .Select(x => x.Sn)
            .FirstOrDefaultAsync(ct);

        DateTime today = DateTime.Today;
        var todayQuery = new QualityQuery(today, today, null, null, QualityGroupBy.Day);
        var monthQuery = new QualityQuery(
            new DateTime(today.Year, today.Month, 1), today, null, null, QualityGroupBy.Day);

        var statistics = new QualityStatisticsService(factory);

        var cases = new List<Case>
        {
            new("Barcode exact query", "P95 < 200 ms", async () =>
            {
                if (string.IsNullOrWhiteSpace(sampleSn)) return;
                await db.TestRecords.AsNoTracking()
                    .Where(x => x.Sn == sampleSn)
                    .OrderByDescending(x => x.AddTime)
                    .Take(20)
                    .ToListAsync(ct);
            }),
            new("Latest 100 records", "P95 < 300 ms", async () =>
            {
                await db.TestRecords.AsNoTracking()
                    .OrderByDescending(x => x.AddTime)
                    .ThenByDescending(x => x.RecId)
                    .Take(100)
                    .ToListAsync(ct);
            }),
            new("Today quality statistics", "P95 < 1 s", async () =>
            {
                await statistics.BuildAsync(todayQuery, ct: ct);
            }),
            new("Monthly statistics", "P95 < 3 s", async () =>
            {
                await statistics.BuildAsync(monthQuery, ct: ct);
            })
        };

        Console.WriteLine();
        Console.WriteLine("=== performance benchmark (suggested targets; valid only on the specified IPC) ===");
        Console.WriteLine($"records: {total:N0}   warmup: {WarmupRuns}   measured: {MeasuredRuns}   sample SN: {sampleSn ?? "-"}");

        foreach (var item in cases)
        {
            for (int i = 0; i < WarmupRuns; i++)
                await item.Action();

            var samples = new List<double>(MeasuredRuns);
            for (int i = 0; i < MeasuredRuns; i++)
            {
                var watch = Stopwatch.StartNew();
                await item.Action();
                watch.Stop();
                samples.Add(watch.Elapsed.TotalMilliseconds);
            }

            samples.Sort();
            double p95 = Percentile(samples, 0.95);
            Console.WriteLine($"{item.Name,-26} P95 = {p95,9:F1} ms   target {item.Target}");
        }
    }

    private static double Percentile(List<double> sorted, double percentile)
    {
        if (sorted.Count == 0) return 0;
        int index = (int)Math.Ceiling(percentile * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }
}