using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Backtest;

/// <summary>
/// 分步限值回算器：用历史记录里已经落库的分步实测值，按 v3 的「每步各判六项」规则重算 OK/NG，
/// 输出「多少台会从 OK 变 NG、集中在哪一步的哪一项」，供上线前评估影响面。
///
/// 三个限制必须如实写在报告里：
///   · 全开阶段的真空度没有单独落库（TestVacuum 只记全闭那一次），无法回算；
///   · 全闭阶段的功率/电流没有单独落库（TestOpenPower 只记全开那一次），无法回算；
///   · 没有规格快照的老记录只能按当前配方限值回算，口径可能与当时不同。
/// </summary>
internal static class Program
{
    private sealed record Options(
        string DbPath, int Days, string? CsvPath, bool IncludeLegacy, int TopExamples);

    private static async Task<int> Main(string[] args)
    {
        var options = Parse(args);
        if (options == null) return 1;

        if (!File.Exists(options.DbPath))
        {
            Console.Error.WriteLine($"database not found: {options.DbPath}");
            return 2;
        }

        string dbPath = await PrepareDatabaseAsync(options.DbPath);

        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

        await using var db = new AppDbContext(dbOptions);

        var models = await db.VacuumSettings
            .AsNoTracking()
            .Include(x => x.StepLimits)
            .ToListAsync();
        foreach (var model in models) model.EnsureStepLimits();
        var modelByName = models.ToDictionary(x => x.ModelName, StringComparer.OrdinalIgnoreCase);

        DateTime since = DateTime.Now.AddDays(-options.Days);
        var records = await db.TestRecords
            .AsNoTracking()
            .Where(x => x.AddTime >= since)
            .OrderBy(x => x.AddTime)
            .ToListAsync();

        if (records.Count == 0)
        {
            Console.WriteLine($"no records in the last {options.Days} day(s).");
            return 0;
        }

        var stats = new Stats();
        var examples = new List<string>();
        var csv = options.CsvPath != null ? new StringBuilder("RecId,ModelName,AddTime,OldVerdict,NewVerdict,NgItems\n") : null;

        foreach (var record in records)
        {
            if (!modelByName.TryGetValue(record.ModelName, out var model))
            {
                stats.UnknownModel++;
                continue;
            }

            var snapshot = SpecSnapshot.TryParse(record.SpecSnapshotJson);
            if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.Steps))
            {
                stats.NoSnapshot++;
                if (!options.IncludeLegacy) continue;
            }

            var enabled = ResolveEnabledSteps(snapshot, model);
            var hits = new List<string>();

            foreach (var step in enabled)
            {
                foreach (var (item, value) in MeasureOf(record, step))
                {
                    if (double.IsNaN(value)) continue;
                    // 判定项开关：现场关掉的指标即使超差也不算 NG（值仍在记录里）
                    if (!IsJudged(snapshot, model, step, item)) continue;
                    var (lo, hi) = LimitOf(snapshot, model, step, item);
                    if (lo > hi) continue; // 限值本身异常，跳过而不是误判
                    if (value < lo || value > hi)
                        hits.Add($"{StepName(step)}.{ItemName(item)}={value:0.##}({lo:0.##}~{hi:0.##})");
                }
            }

            bool newNg = hits.Count > 0;
            bool oldNg = string.Equals(record.TestValue, "NG", StringComparison.OrdinalIgnoreCase);

            stats.Total++;
            if (oldNg) stats.OldNg++;
            if (newNg) stats.NewNg++;

            if (!oldNg && newNg)
            {
                stats.OkToNg++;
                foreach (var hit in hits)
                {
                    string key = hit[..hit.IndexOf('=')];
                    stats.Cause[key] = stats.Cause.GetValueOrDefault(key) + 1;
                }
                if (examples.Count < options.TopExamples)
                    examples.Add($"{record.RecId} {record.ModelName} {record.AddTime:MM-dd HH:mm} -> {string.Join(" / ", hits)}");
            }
            else if (oldNg && !newNg)
            {
                stats.NgToOk++;
            }

            csv?.Append(CultureInfo.InvariantCulture,
                $"{record.RecId},{record.ModelName},{record.AddTime:yyyy-MM-dd HH:mm:ss}," +
                $"{(oldNg ? "NG" : "OK")},{(newNg ? "NG" : "OK")},\"{string.Join("; ", hits)}\"\n");
        }

        Print(options, stats, examples);

        if (csv != null && options.CsvPath != null)
        {
            await File.WriteAllTextAsync(options.CsvPath, csv.ToString(), new UTF8Encoding(false));
            Console.WriteLine($"\nCSV written: {options.CsvPath}");
        }

        return 0;
    }

    private sealed class Stats
    {
        public int Total, OldNg, NewNg, OkToNg, NgToOk, NoSnapshot, UnknownModel;
        public readonly Dictionary<string, int> Cause = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// 回算是只读分析，绝不改生产库：库还没升级到 v3 时，复制一份到临时目录再跑迁移，
    /// 迁移里的回填 SQL 会把当前整机限值复制到五个步骤，正好作为「升级后首日」的基线。
    /// </summary>
    private static async Task<string> PrepareDatabaseAsync(string sourcePath)
    {
        // 三处特征都要在：分步限值表 + 判定开关列 + 全开/全闭派生量列。
        // 任一缺失都说明库还停在旧版本，直接查会 "no such column"。
        if (await ColumnExistsAsync(sourcePath, "model_step_limits", "JudgedItems")
            && await ColumnExistsAsync(sourcePath, "testrecord", "TestOpenVac"))
        {
            return sourcePath;
        }

        string copyPath = Path.Combine(Path.GetTempPath(), $"ots_backtest_{Guid.NewGuid():N}.db");
        File.Copy(sourcePath, copyPath, overwrite: true);

        var copyOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={copyPath}")
            .Options;
        await using (var copy = new AppDbContext(copyOptions))
        {
            await copy.Database.MigrateAsync();
        }

        Console.WriteLine($"note: model_step_limits missing in source; migrated a temporary copy");
        Console.WriteLine($"      -> {copyPath}");
        Console.WriteLine();
        return copyPath;
    }

    private static async Task<bool> ColumnExistsAsync(string dbPath, string table, string column)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void Print(Options options, Stats s, List<string> examples)
    {
        Console.WriteLine($"DB      : {options.DbPath}");
        Console.WriteLine($"Range   : last {options.Days} day(s)");
        Console.WriteLine(new string('-', 68));
        Console.WriteLine($"records analysed      : {s.Total}");
        Console.WriteLine($"old NG (as recorded)  : {s.OldNg}  ({Pct(s.OldNg, s.Total)})");
        Console.WriteLine($"new NG (per-step v3)  : {s.NewNg}  ({Pct(s.NewNg, s.Total)})");
        Console.WriteLine($"OK -> NG (newly fail) : {s.OkToNg}  ({Pct(s.OkToNg, s.Total)})");
        Console.WriteLine($"NG -> OK (loosened)   : {s.NgToOk}");
        Console.WriteLine($"no spec snapshot      : {s.NoSnapshot}" + (options.IncludeLegacy ? " (included)" : " (skipped)"));
        Console.WriteLine($"unknown model         : {s.UnknownModel}");

        if (s.Cause.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("new NG breakdown (step.item : count)");
            foreach (var (key, count) in s.Cause.OrderByDescending(x => x.Value))
                Console.WriteLine($"  {key,-28} {count}");
        }

        if (examples.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("examples");
            foreach (var line in examples) Console.WriteLine("  " + line);
        }

        Console.WriteLine();
        Console.WriteLine("note: derived values (open vacuum, closed power/current/flow/inlet) are only");
        Console.WriteLine("      backtested for records written after v3.3; older rows store 0 and are skipped.");
    }

    private static string Pct(int part, int total)
        => total == 0 ? "0.0%" : (part * 100.0 / total).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static List<string> ResolveEnabledSteps(SpecSnapshot? snapshot, VacuumModelSetting model)
    {
        if (snapshot != null && !string.IsNullOrWhiteSpace(snapshot.Steps))
            return snapshot.Steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(x => TestSteps.All.Contains(x, StringComparer.OrdinalIgnoreCase))
                .ToList();

        var steps = new List<string>();
        if (model.EnableOpenTest) steps.Add(TestSteps.Open);
        if (model.EnableEta1Test) steps.Add(TestSteps.Eta1);
        if (model.EnableEta2Test) steps.Add(TestSteps.Eta2);
        if (model.EnableEta3Test) steps.Add(TestSteps.Eta3);
        if (model.EnableVacTest) steps.Add(TestSteps.Vac);
        return steps;
    }

    /// <summary>取该步骤在记录里落库的实测值；值为 0 的派生量视为「该记录没有这一项」。</summary>
    private static IEnumerable<(string Item, double Value)> MeasureOf(TestRecord r, string step)
    {
        switch (step)
        {
            case TestSteps.Open:
                yield return (JudgeItemKeys.Power, r.TestOpenPower);
                yield return (JudgeItemKeys.Current, r.TestOpenCurrent);
                yield return (JudgeItemKeys.Flow, r.TestQ);
                if (r.TestOpenVac != 0) yield return (JudgeItemKeys.Vacuum, r.TestOpenVac);
                if (r.TestOpenP2 != 0) yield return (JudgeItemKeys.InletPower, r.TestOpenP2);
                if (r.TestOpenEta != 0) yield return (JudgeItemKeys.InletEfficiency, r.TestOpenEta);
                break;
            case TestSteps.Eta1:
                yield return (JudgeItemKeys.InletPower, r.TestP2);
                yield return (JudgeItemKeys.InletEfficiency, r.TestEta);
                yield return (JudgeItemKeys.Power, r.TestPow1);
                yield return (JudgeItemKeys.Current, r.TestCur1);
                yield return (JudgeItemKeys.Flow, r.TestQ1);
                yield return (JudgeItemKeys.Vacuum, r.TestVacuum1);
                break;
            case TestSteps.Eta2:
                yield return (JudgeItemKeys.InletPower, r.TestP22);
                yield return (JudgeItemKeys.InletEfficiency, r.TestEta2);
                yield return (JudgeItemKeys.Power, r.TestPow2);
                yield return (JudgeItemKeys.Current, r.TestCur2);
                yield return (JudgeItemKeys.Flow, r.TestQ2);
                yield return (JudgeItemKeys.Vacuum, r.TestVacuum2);
                break;
            case TestSteps.Eta3:
                yield return (JudgeItemKeys.InletPower, r.TestP3);
                yield return (JudgeItemKeys.InletEfficiency, r.TestEta3);
                yield return (JudgeItemKeys.Power, r.TestPow3);
                yield return (JudgeItemKeys.Current, r.TestCur3);
                yield return (JudgeItemKeys.Flow, r.TestQ3);
                yield return (JudgeItemKeys.Vacuum, r.TestVacuum3);
                break;
            case TestSteps.Vac:
                yield return (JudgeItemKeys.Vacuum, r.TestVacuum);
                if (r.TestVacPower != 0) yield return (JudgeItemKeys.Power, r.TestVacPower);
                if (r.TestVacCurrent != 0) yield return (JudgeItemKeys.Current, r.TestVacCurrent);
                if (r.TestVacQ != 0) yield return (JudgeItemKeys.Flow, r.TestVacQ);
                if (r.TestVacP2 != 0) yield return (JudgeItemKeys.InletPower, r.TestVacP2);
                if (r.TestVacEta != 0) yield return (JudgeItemKeys.InletEfficiency, r.TestVacEta);
                break;
        }
    }

    /// <summary>该指标当时是否参与判定：优先看冻结快照，老记录退回当前配方。</summary>
    private static bool IsJudged(SpecSnapshot? snapshot, VacuumModelSetting model, string step, string item)
    {
        var frozen = snapshot?.StepLimit(step);
        return frozen != null ? frozen.IsJudged(item) : model.GetStepLimit(step).IsJudged(item);
    }

    /// <summary>优先用记录冻结的限值；老记录没有分步快照时退回当前配方。</summary>
    private static (double Lo, double Hi) LimitOf(
        SpecSnapshot? snapshot, VacuumModelSetting model, string step, string item)
    {
        var frozen = snapshot?.StepLimit(step);
        var live = model.GetStepLimit(step);

        return item switch
        {
            JudgeItemKeys.Power => frozen != null ? (frozen.PowerLo, frozen.PowerHi) : (live.PowerLo, live.PowerHi),
            JudgeItemKeys.Current => frozen != null ? (frozen.CurLo, frozen.CurHi) : (live.CurLo, live.CurHi),
            JudgeItemKeys.Flow => frozen != null ? (frozen.QLo, frozen.QHi) : (live.QLo, live.QHi),
            JudgeItemKeys.Vacuum => frozen != null ? (frozen.VacLo, frozen.VacHi) : (live.VacLo, live.VacHi),
            JudgeItemKeys.InletPower => frozen != null ? (frozen.P2Lo, frozen.P2Hi) : (live.P2Lo, live.P2Hi),
            _ => frozen != null ? (frozen.EfficLo, frozen.EfficHi) : (live.EfficLo, live.EfficHi)
        };
    }

    private static string StepName(string step) => step switch
    {
        TestSteps.Open => "Open",
        TestSteps.Eta1 => "Eta1",
        TestSteps.Eta2 => "Eta2",
        TestSteps.Eta3 => "Eta3",
        _ => "Vac"
    };

    private static string ItemName(string item) => item switch
    {
        JudgeItemKeys.Power => "Power",
        JudgeItemKeys.Current => "Current",
        JudgeItemKeys.Flow => "Flow",
        JudgeItemKeys.Vacuum => "Vacuum",
        JudgeItemKeys.InletPower => "InletPower",
        _ => "Efficiency"
    };

    private static Options? Parse(string[] args)
    {
        string? dbPath = null;
        int days = 30;
        string? csvPath = null;
        bool includeLegacy = false;
        int topExamples = 10;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--db":
                    if (++i >= args.Length) return Usage("--db requires a path");
                    dbPath = args[i];
                    break;
                case "--days":
                    if (++i >= args.Length || !int.TryParse(args[i], out days)) return Usage("--days requires a number");
                    break;
                case "--csv":
                    if (++i >= args.Length) return Usage("--csv requires a path");
                    csvPath = args[i];
                    break;
                case "--include-legacy":
                    includeLegacy = true;
                    break;
                case "--top":
                    if (++i >= args.Length || !int.TryParse(args[i], out topExamples)) return Usage("--top requires a number");
                    break;
                case "--help":
                case "-h":
                    return Usage(null);
                default:
                    return Usage($"unknown argument: {args[i]}");
            }
        }

        if (string.IsNullOrWhiteSpace(dbPath)) return Usage("--db is required");
        return new Options(dbPath, Math.Max(1, days), csvPath, includeLegacy, Math.Clamp(topExamples, 0, 100));
    }

    private static Options? Usage(string? error)
    {
        if (error != null) Console.Error.WriteLine("error: " + error);
        Console.Error.WriteLine("""
            Usage: OnlineTestSystem.Backtest --db <path to OnlineTest.db> [options]

              --days N           look back N days (default 30)
              --csv <path>       write per-record verdict comparison
              --include-legacy   also analyse records without a spec snapshot
                                 (uses current recipe limits, may differ from test-time)
              --top N            number of example rows to print (default 10)
            """);
        return null;
    }
}
