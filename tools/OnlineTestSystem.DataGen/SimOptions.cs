namespace OnlineTestSystem.DataGen;

/// <summary>仿真数据生成参数。所有上限都做了安全钳制，避免一次误操作写爆磁盘。</summary>
internal sealed class SimOptions
{
    public string? DbPath { get; private set; }
    public int Days { get; private set; } = 180;
    public int PerDay { get; private set; } = 260;
    public int Seed { get; private set; } = 20261210;
    public int Models { get; private set; } = 2;
    public double BaseNgRate { get; private set; } = 0.026;
    public double LegacyPercent { get; private set; } = 8;
    public bool KeepExisting { get; private set; }
    public bool SkipAlerts { get; private set; }
    public bool IncludeSunday { get; private set; }
    public bool Perf { get; private set; }
    public bool Help { get; private set; }
    public string? Error { get; private set; }

    public static SimOptions Parse(string[] args)
    {
        var o = new SimOptions();

        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;

            switch (key)
            {
                case "--db": o.DbPath = Next(); break;
                case "--days": o.Days = ParseInt(Next(), o.Days, 1, 2000); break;
                case "--per-day": o.PerDay = ParseInt(Next(), o.PerDay, 1, 5000); break;
                case "--seed": o.Seed = ParseInt(Next(), o.Seed, int.MinValue, int.MaxValue); break;
                case "--models": o.Models = ParseInt(Next(), o.Models, 1, 50); break;
                case "--ng-rate": o.BaseNgRate = ParseDouble(Next(), o.BaseNgRate, 0, 0.5); break;
                case "--legacy-percent": o.LegacyPercent = ParseDouble(Next(), o.LegacyPercent, 0, 50); break;
                case "--keep": o.KeepExisting = true; break;
                case "--skip-alerts": o.SkipAlerts = true; break;
                case "--include-sunday": o.IncludeSunday = true; break;
                case "--perf": o.Perf = true; break;
                case "-h":
                case "--help": o.Help = true; break;
                default: o.Error = $"Unknown argument: {key}"; break;
            }
        }

        return o;
    }

    private static int ParseInt(string? text, int fallback, int min, int max)
        => int.TryParse(text, out int value) ? Math.Clamp(value, min, max) : fallback;

    private static double ParseDouble(string? text, double fallback, double min, double max)
        => double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double value)
            ? Math.Clamp(value, min, max)
            : fallback;

    public static void PrintUsage()
    {
        Console.WriteLine("""
            OnlineTestSystem simulation data generator

            Usage: dotnet run --project tools/OnlineTestSystem.DataGen -- [options]

              --db <path>            target SQLite file (default: newest Data/OnlineTest.db under the WPF bin folder)
              --days <n>             how many days back to generate            (default 180, max 2000)
              --per-day <n>          units per working day                    (default 320, max 5000)
              --seed <n>             random seed, same seed = same data       (default 20261210)
              --models <n>           how many model settings to use           (default 2)
              --ng-rate <0-0.5>      base NG probability before assignable causes (default 0.032)
              --legacy-percent <p>   earliest p% of days written without spec snapshot (default 8)
              --keep                 keep previously generated SIM- rows instead of clearing them
              --skip-alerts          do not run the SPC alert scan afterwards
              --include-sunday       generate records on Sundays too
              --perf                 run the P95 query benchmark after generation
              -h, --help             show this help

            Suggested 1,000,000-record benchmark:
              --days 1000 --per-day 1000 --seed 20261230 --skip-alerts --perf
            """);
    }
}
