using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.DataGen;

internal sealed class SqliteDbContextFactory : IDbContextFactory<AppDbContext>
{
    private readonly DbContextOptions<AppDbContext> _options;

    public SqliteDbContextFactory(string path)
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;
    }

    public AppDbContext CreateDbContext() => new(_options);
}

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var options = SimOptions.Parse(args);
        if (options.Help)
        {
            SimOptions.PrintUsage();
            return 0;
        }

        if (options.Error != null)
        {
            Console.Error.WriteLine(options.Error);
            SimOptions.PrintUsage();
            return 2;
        }

        string dbPath = ResolveDbPath(options.DbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        Console.WriteLine($"database  : {dbPath}");

        var factory = new SqliteDbContextFactory(dbPath);
        IDbContextFactory<AppDbContext> contextFactory = factory;

        await using (var db = await contextFactory.CreateDbContextAsync())
        {
            await DatabaseInitializer.InitializeAsync(db);
        }

        Console.WriteLine($"range     : {options.Days} days, ~{options.PerDay} units/day, seed {options.Seed}");

        var watch = Stopwatch.StartNew();
        var stats = await new SimDataGenerator(factory).RunAsync(options);
        watch.Stop();

        Console.WriteLine();
        Console.WriteLine("=== generation ===");
        Console.WriteLine($"inserted records : {stats.Inserted:N0}  (units {stats.Units:N0}, retests {stats.Retests:N0})");
        Console.WriteLine($"OK / NG          : {stats.Ok:N0} / {stats.Ng:N0}   yield {Percent(stats.Ok, stats.Ok + stats.Ng)}");
        Console.WriteLine($"untraceable rows : {stats.Untraceable:N0} (no barcode)");
        Console.WriteLine($"device events    : {stats.Events:N0}");
        Console.WriteLine($"cleared before   : {stats.ClearedRecords:N0} records, {stats.ClearedEvents:N0} events, {stats.ClearedAlerts:N0} alerts");
        Console.WriteLine($"time span        : {stats.From:yyyy-MM-dd HH:mm} .. {stats.To:yyyy-MM-dd HH:mm}");
        Console.WriteLine($"db size          : {stats.DbBytes / 1024.0 / 1024.0:F1} MB    elapsed {watch.Elapsed.TotalSeconds:F1}s");

        await using (var db = await contextFactory.CreateDbContextAsync())
        {
            var byModel = await db.TestRecords
                .Where(x => x.AddTime >= stats.From.Date)
                .GroupBy(x => x.ModelName)
                .Select(g => new { Model = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .ToListAsync();

            Console.WriteLine("by model         : " + string.Join(", ", byModel.Select(x => $"{x.Model} {x.Count:N0}")));

            int versions = await db.TestRecords
                .Where(x => x.AddTime >= stats.From.Date && x.SpecSnapshotJson != "")
                .Select(x => x.SpecSnapshotJson)
                .Distinct()
                .CountAsync();
            Console.WriteLine($"spec versions    : {versions} distinct snapshot(s) across models");
        }

        var query = new QualityQuery(stats.From.Date, stats.To.Date, null, null, QualityGroupBy.Day);

        if (!options.SkipAlerts)
        {
            Console.WriteLine();
            Console.WriteLine("=== spc alerts ===");
            var alertService = new QualityAlertService(factory);
            var scan = await alertService.ScanAsync(query);
            var alerts = await alertService.QueryAsync(new QualityAlertQuery(MaxRows: 500));

            var rng = new Random(options.Seed);
            int acked = 0, resolved = 0;
            foreach (var alert in alerts)
            {
                double dice = rng.NextDouble();
                if (dice < 0.34)
                {
                    if (await alertService.AcknowledgeAsync(alert.Id, "sim-operator", "已通知线长，持续观察"))
                        acked++;
                }
                else if (dice < 0.52)
                {
                    if (await alertService.ResolveAsync(alert.Id, "sim-engineer", "已排查并调整，复测确认正常"))
                        resolved++;
                }
            }

            var alertSummary = await alertService.GetSummaryAsync();
            Console.WriteLine($"new / refreshed  : {scan.Created} / {scan.Updated}");
            Console.WriteLine($"acknowledged     : {acked}, resolved {resolved}");
            Console.WriteLine($"open critical    : {alertSummary.OpenCritical}, open warning {alertSummary.OpenWarning}, total {alertSummary.Total}");
        }

        Console.WriteLine();
        Console.WriteLine("=== quality statistics (same code path as the quality page) ===");
        var summary = await new QualityStatisticsService(factory).BuildAsync(query);
        Console.WriteLine($"total / ok / ng  : {summary.Total:N0} / {summary.Ok:N0} / {summary.Ng:N0}   yield {summary.YieldPercent:F1}%");
        Console.WriteLine($"ng occurrences   : {summary.NgOccurrences:N0}, unlocated {summary.NgWithoutReason:N0}");
        Console.WriteLine($"takt avg / uph   : {summary.Takt.AverageSeconds:F1}s / {summary.Takt.UnitsPerHour:F1}");
        Console.WriteLine($"idle gaps        : {summary.Takt.IdleCount}  ({summary.Takt.IdleSeconds / 3600.0:F1}h)");

        var health = summary.DataHealth;
        Console.WriteLine($"data health      : {health.ScorePercent:F1}% [{health.Status}]  " +
                          $"traceable {health.TraceabilityPercent:F1}%, snapshot {health.SnapshotPercent:F1}%, " +
                          $"env {health.EnvironmentPercent:F1}%, ng-located {health.NgLocationPercent:F1}%");

        Console.WriteLine();
        Console.WriteLine("model / item          n     mean        cp     cpk   limits   version");
        foreach (var row in summary.Capability
                     .GroupBy(x => (x.ModelName, x.ItemKey))
                     .Select(g => g.OrderByDescending(x => x.Count).First())
                     .OrderBy(x => x.ModelName, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(x => x.ItemKey, StringComparer.Ordinal)
                     .Take(14))
        {
            Console.WriteLine(
                $"{Trim(row.ModelName, 12),-12} {Trim(row.ItemKey, 10),-10} {row.Count,6:N0} " +
                $"{row.Mean,10:F2} {Fmt(row.Cp),6} {Fmt(row.Cpk),7} " +
                $"snap   ");
        }

        Console.WriteLine();
        Console.WriteLine("top ng reasons   : " + string.Join(", ",
            summary.NgReasons.Take(6).Select(r => $"{r.Key} {r.Count} ({r.Percent:F1}%)")));

        var insight = await new QualityInsightService(factory).BuildAsync(query);
        Console.WriteLine();
        Console.WriteLine("=== insights / advanced tabs ===");
        Console.WriteLine($"first pass       : units {insight.FirstPass.Units:N0}, fpy {insight.FirstPass.FpyPercent:F1}%, " +
                          $"final {insight.FirstPass.FinalYieldPercent:F1}%, recovery {insight.FirstPass.RecoveryPercent:F1}%, " +
                          $"retested {insight.FirstPass.RetestedUnits:N0}");
        Console.WriteLine($"sections         : retest rows {insight.Retests.Count}, env {insight.Environment.Count}, " +
                          $"calibration {insight.Calibrations.Count}, margin {insight.Margins.Count}, " +
                          $"too-many-records {insight.TooManyRecords}");

        var advanced = await new QualityAdvancedAnalysisService(factory).BuildAsync(query);
        Console.WriteLine($"advanced         : changes {advanced.ChangeComparisons.Count}, patterns {advanced.DefectPatterns.Count}, " +
                          $"pairs {advanced.DefectPairs.Count}, events {advanced.DeviceEventPareto.Count}, " +
                          $"trends {advanced.TrendForecasts.Count}, distributions {advanced.Distributions.Count}, " +
                          $"timeline {advanced.Timeline.Count}{(advanced.TimelineTruncated ? " (truncated)" : "")}");

        if (options.Perf)
            await PerformanceBenchmark.RunAsync(contextFactory);

        Console.WriteLine();
        Console.WriteLine("Done. Open the app, go to the quality page and pick the same date range.");
        return 0;
    }

    private static string Fmt(double? value)
        => value.HasValue ? value.Value.ToString("F2", CultureInfo.InvariantCulture) : "-";

    private static string Percent(int part, int total)
        => total > 0 ? (part * 100.0 / total).ToString("F1", CultureInfo.InvariantCulture) + "%" : "n/a";

    private static string Trim(string text, int max)
        => text.Length <= max ? text : text[..max];

    /// <summary>
    /// 默认落点与应用一致：AppContext.BaseDirectory/Data/OnlineTest.db。
    /// 开发期从仓库根运行时，优先复用 WPF 输出目录里已经存在的那份库，避免「生成了但打开看不到」。
    /// </summary>
    private static string ResolveDbPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath);

        string? root = FindRepoRoot();
        if (root != null)
        {
            string binDir = Path.Combine(root, "src", "OnlineTestSystem.Wpf", "bin");
            if (Directory.Exists(binDir))
            {
                var candidates = Directory
                    .EnumerateFiles(binDir, "OnlineTest.db", SearchOption.AllDirectories)
                    .Where(p => p.Replace('\\', '/').Contains("/Data/"))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToList();

                if (candidates.Count > 0) return candidates[0];

                return Path.Combine(binDir, "Debug", "net8.0-windows", "Data", "OnlineTest.db");
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "Data", "OnlineTest.db");
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OnlineTestSystem.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        return null;
    }
}
