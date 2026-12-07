using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

public sealed record LegacyImportResult(int ModelsImported, int RecordsImported, bool IniImported, int ModelsUpdated = 0);

/// <summary>
/// 从原 VB6 目录的 4 个 INI 文件与 Dump20241201.sql 导入历史配置及数据到 SQLite。
/// </summary>
public sealed class LegacyImporter
{
    private readonly IDbContextFactory<AppDbContext> _factory;

    public LegacyImporter(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<LegacyImportResult> ImportFromLegacyDirectoryAsync(string legacyDirectory, CancellationToken ct = default)
    {
        if (!Directory.Exists(legacyDirectory))
            throw new DirectoryNotFoundException(legacyDirectory);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        await using var db = await _factory.CreateDbContextAsync(ct);

        bool iniImported = await ImportIniFilesAsync(db, legacyDirectory, ct);
        var (models, records, modelsUpdated) = await ImportSqlDumpsAsync(db, legacyDirectory, ct);
        await db.SaveChangesAsync(ct);

        await SyncSetParaToModelAsync(db, legacyDirectory, ct);
        await SyncChanLiangToModelAsync(db, legacyDirectory, ct);
        await db.SaveChangesAsync(ct);

        return new LegacyImportResult(models, records, iniImported, modelsUpdated);
    }

    private static async Task<bool> ImportIniFilesAsync(AppDbContext db, string dir, CancellationToken ct)
    {
        bool any = false;
        var setParaPath = Path.Combine(dir, "SetPara.ini");
        var amendPath = Path.Combine(dir, "Amend.ini");
        var comPath = Path.Combine(dir, "COMPARA.ini");
        var clPath = Path.Combine(dir, "ChanLiang.ini");

        var runtime = await db.RuntimeSettings.FirstOrDefaultAsync(ct) ?? new AppRuntimeSettings();
        if (runtime.Id == 0) db.RuntimeSettings.Add(runtime);

        if (File.Exists(comPath))
        {
            var ini = ParseIni(comPath);
            if (int.TryParse(GetIni(ini, "COM", "4I4D"), out int c4)) runtime.Com4I4D = $"COM{c4}";
            if (int.TryParse(GetIni(ini, "COM", "871XC"), out int c8)) runtime.Com871XC = $"COM{c8}";
            if (int.TryParse(GetIni(ini, "COM", "218A"), out int c2)) runtime.Com218A = $"COM{c2}";
            runtime.UseMockHardware = false;
            any = true;
        }

        if (File.Exists(setParaPath))
        {
            var ini = ParseIni(setParaPath);
            var modelName = GetIni(ini, "MOTORPARA", "MOTORNAME");
            if (!string.IsNullOrWhiteSpace(modelName)) runtime.ActiveModelName = modelName;

            // 测试项组合自 v2 起随配方走：这里仍写全局列，是为了在机型尚不存在时
            // （ini 指向的机型要等 SQL dump 插入）留下「待继承的默认值」；
            // 机型存在时以 SyncSetParaToModelAsync 写入配方为准。
#pragma warning disable CS0618 // 合法用途：导入 VB6 ini 时存为新建配方的默认值
            runtime.EnableOpenTest = ParseVbBool(GetIni(ini, "SETCOMBIN", "OPENTEST"), runtime.EnableOpenTest);
            runtime.EnableEta1Test = ParseVbBool(GetIni(ini, "SETCOMBIN", "ETATEST"), runtime.EnableEta1Test);
            runtime.EnableEta2Test = ParseVbBool(GetIni(ini, "SETCOMBIN", "ETATEST2"), runtime.EnableEta2Test);
            runtime.EnableEta3Test = ParseVbBool(GetIni(ini, "SETCOMBIN", "ETATEST3"), runtime.EnableEta3Test);
            runtime.EnableVacTest = ParseVbBool(GetIni(ini, "SETCOMBIN", "VACTEST"), runtime.EnableVacTest);
#pragma warning restore CS0618
            any = true;
        }

        if (File.Exists(amendPath))
        {
            var ini = ParseIni(amendPath);
            await UpsertProfileAsync(db, "Amend3a", ini, ct);
            await UpsertProfileAsync(db, "Amend3b", ini, ct);
            any = true;
        }

        if (File.Exists(clPath))
        {
            var ini = ParseIni(clPath);
            var stats = await db.ShiftStatistics.FirstOrDefaultAsync(ct) ?? new ShiftStatistics();
            if (stats.Id == 0) db.ShiftStatistics.Add(stats);

            stats.SerialNumber = GetIni(ini, "CL", "LiuShui") ?? stats.SerialNumber;
            if (int.TryParse(GetIni(ini, "CL", "TotalNum"), out int tot)) stats.TotalNum = tot;
            if (int.TryParse(GetIni(ini, "CL", "OKNum"), out int ok)) stats.OkNum = ok;
            if (int.TryParse(GetIni(ini, "CL", "NGNum"), out int ng)) stats.NgNum = ng;
            if (double.TryParse(GetIni(ini, "CL", "OKPercent"), NumberStyles.Any, CultureInfo.InvariantCulture, out double pct)) stats.OkPercent = pct;
            // VB6 的 UseSN 只在 ini 里留痕；条码开关自 v2 起随配方，
            // 由 SyncChanLiangToModelAsync 在机型插入后同步到 VacuumModelSetting.UseBarcode。
            stats.UseSn = GetIni(ini, "CL", "UseSN") == "1";
            stats.UpdatedAt = DateTime.Now;
            any = true;
        }

        return any;
    }

    private static async Task UpsertProfileAsync(AppDbContext db, string key, Dictionary<string, Dictionary<string, string>> ini, CancellationToken ct)
    {
        var p = await db.CalibrationProfiles.FirstOrDefaultAsync(x => x.ProfileKey == key, ct);
        if (p == null)
        {
            p = new CalibrationProfile { ProfileKey = key };
            db.CalibrationProfiles.Add(p);
        }
        p.KP2 = ParseDouble(GetIni(ini, key, "KP2"), p.KP2);
        p.KEta = ParseDouble(GetIni(ini, key, "KETA"), p.KEta);
        p.KOpenQ = ParseDouble(GetIni(ini, key, "KOPENQ"), p.KOpenQ);
        p.KOpenCur = ParseDouble(GetIni(ini, key, "KOPENCUR"), p.KOpenCur);
        p.KOpenPow = ParseDouble(GetIni(ini, key, "KOPENPOW"), p.KOpenPow);
        p.KShutH = ParseDouble(GetIni(ini, key, "KSHUTH"), p.KShutH);
        p.KRpm = ParseDouble(GetIni(ini, key, "KRPM"), p.KRpm);
        p.StandardVoltage = ParseDouble(GetIni(ini, key, "V"), p.StandardVoltage);
    }

    private static async Task<(int Models, int Records, int ModelsUpdated)> ImportSqlDumpsAsync(AppDbContext db, string dir, CancellationToken ct)
    {
        int modelCount = 0, recCount = 0, modelUpdated = 0;
        foreach (var sqlFile in Directory.GetFiles(dir, "*.sql"))
        {
            var text = await File.ReadAllTextAsync(sqlFile, Encoding.UTF8, ct);
            foreach (Match m in Regex.Matches(text, @"INSERT INTO `vacuumset` VALUES\s*(.+?);", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                foreach (var tuple in SplitSqlTuples(m.Groups[1].Value))
                {
                    if (tuple.Count < 28) continue;
                    var modelName = tuple[1];
                    // ⚠️ 旧库为准覆盖同名机种。原来这里是 continue 跳过，
                    // 会让 DatabaseInitializer 的种子数据把真实配方挡在门外（导入后参数是错的）。
                    var target = await db.VacuumSettings.FirstOrDefaultAsync(x => x.ModelName == modelName, ct);
                    bool isNew = target == null;
                    target ??= new VacuumModelSetting { ModelName = modelName };

                    target.LineNum = ParseInt(tuple[2], 1);
                    target.OpenPowerHi = ParseDouble(tuple[3], 800);
                    target.OpenPowerLo = ParseDouble(tuple[4], 0);
                    target.QHi = ParseDouble(tuple[5], 100);
                    target.QLo = ParseDouble(tuple[6], 0);
                    target.EfficHi = ParseDouble(tuple[7], 90);
                    target.EfficLo = ParseDouble(tuple[8], 10);
                    target.P2Hi = ParseDouble(tuple[9], 900);
                    target.P2Lo = ParseDouble(tuple[10], 0);
                    target.VacuumHi = ParseDouble(tuple[11], 50);
                    target.VacuumLo = ParseDouble(tuple[12], 0);
                    target.P3Hi = ParseDouble(tuple[13], 2000);
                    target.P3Lo = ParseDouble(tuple[14], 0);
                    target.QTime = ParseInt(tuple[15], 5);
                    target.EtaTime = ParseInt(tuple[16], 5);
                    target.VacTime = ParseInt(tuple[17], 5);
                    target.PHosize = ParseDouble(tuple[18], 19);
                    target.AddTime = DateTime.TryParse(tuple[19], out var dt) ? dt : DateTime.Now;
                    target.PHosize2 = ParseDouble(tuple[20], 16);
                    target.PHosize3 = ParseDouble(tuple[21], 23);
                    target.EtaTime2 = ParseInt(tuple[22], 10);
                    target.EtaTime3 = ParseInt(tuple[23], 10);
                    target.OpenCurHi = ParseDouble(tuple[24], 10);
                    target.OpenCurLo = ParseDouble(tuple[25], 0);
                    target.RotateVol = ParseDouble(tuple[26], 220);
                    target.OpenHosize = ParseDouble(tuple[27], 50);
                    target.UnitIsLiterPerSec = tuple.Count > 28 && ParseInt(tuple[28], 0) != 0;
                    // NgTime 原库 vacuumset 没有这一列（VB6 只存在 SetPara.ini），此处不覆盖，保留现值。

                    if (isNew)
                    {
                        db.VacuumSettings.Add(target);
                        modelCount++;
                    }
                    else
                    {
                        modelUpdated++;
                    }
                }
            }

            foreach (Match m in Regex.Matches(text, @"INSERT INTO `testrecord` VALUES\s*(.+?);", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                foreach (var tuple in SplitSqlTuples(m.Groups[1].Value))
                {
                    if (tuple.Count < 32) continue;
                    var recId = tuple[0];
                    if (await db.TestRecords.AnyAsync(x => x.RecId == recId, ct)) continue;

                    db.TestRecords.Add(new TestRecord
                    {
                        RecId = recId,
                        Sn = tuple[1],
                        ModelName = tuple[2],
                        LineNum = ParseInt(tuple[3], 1),
                        TestOpenPower = ParseDouble(tuple[4], 0),
                        TestQ = ParseDouble(tuple[5], 0),
                        TestOpenCurrent = ParseDouble(tuple[6], 0),
                        Rpm = ParseInt(tuple[7], 0),
                        TestVacuum = ParseDouble(tuple[8], 0),
                        TestP22 = ParseDouble(tuple[9], 0),
                        TestEta2 = ParseDouble(tuple[10], 0),
                        TestP2 = ParseDouble(tuple[11], 0),
                        TestEta = ParseDouble(tuple[12], 0),
                        TestValue = tuple[13],
                        AddTime = DateTime.TryParse(tuple[14], out var dt) ? dt : DateTime.Now,
                        TestP3 = ParseDouble(tuple[15], 0),
                        TestEta3 = ParseDouble(tuple[16], 0),
                        ExportP = ParseDouble(tuple[17], 0),
                        ExportEta = tuple[18],
                        TestPow1 = ParseDouble(tuple[19], 0),
                        TestPow2 = ParseDouble(tuple[20], 0),
                        TestPow3 = ParseDouble(tuple[21], 0),
                        TestCur1 = ParseDouble(tuple[22], 0),
                        TestCur2 = ParseDouble(tuple[23], 0),
                        TestCur3 = ParseDouble(tuple[24], 0),
                        TestQ1 = ParseDouble(tuple[25], 0),
                        TestQ2 = ParseDouble(tuple[26], 0),
                        TestQ3 = ParseDouble(tuple[27], 0),
                        TestVacuum1 = ParseDouble(tuple[28], 0),
                        TestVacuum2 = ParseDouble(tuple[29], 0),
                        TestVacuum3 = ParseDouble(tuple[30], 0),
                        Unit = tuple[31] == "0" ? "L/s" : tuple[31]
                    });
                    recCount++;
                }
            }
        }
        return (modelCount, recCount, modelUpdated);
    }

    private static List<List<string>> SplitSqlTuples(string valuesClause)
    {
        var result = new List<List<string>>();
        var currentTuple = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        int depth = 0;

        for (int i = 0; i < valuesClause.Length; i++)
        {
            char c = valuesClause[i];
            if (c == '\'' && (i == 0 || valuesClause[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
                continue;
            }
            if (!inQuotes)
            {
                if (c == '(')
                {
                    if (depth == 0)
                    {
                        currentTuple = new List<string>();
                        sb.Clear();
                    }
                    depth++;
                    continue;
                }
                if (c == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        currentTuple.Add(sb.ToString().Trim());
                        sb.Clear();
                        result.Add(currentTuple);
                    }
                    continue;
                }
                if (c == ',' && depth == 1)
                {
                    currentTuple.Add(sb.ToString().Trim());
                    sb.Clear();
                    continue;
                }
            }
            if (depth >= 1) sb.Append(c);
        }

        return result;
    }

    /// <summary>
    /// 用 SetPara.ini 覆盖活动机种的运行期参数。
    /// 依据：VB6 运行期唯一的参数来源是 ini（frmMain.frm:2041 GetCleanerParaINI → modMain.bas:371-404），
    /// vacuumset 表只在 frmCleaner 里做机种列表/编辑。dump 与 ini 冲突时（EfficLo、P3Hi、Unit）以 ini 为准，
    /// 否则导入后的判定标准与老程序运行期不一致。
    /// ⚠️ 与 VB6 的唯一有意偏差：VB6 用 Val(GetINI(...))，key 缺失会得到 0；
    /// 这里改为「key 缺失或无法解析则保留原值」，避免残缺 ini 把上下限清零导致永久 NG。
    /// </summary>
    private static async Task SyncSetParaToModelAsync(AppDbContext db, string dir, CancellationToken ct)
    {
        var setParaPath = Path.Combine(dir, "SetPara.ini");
        if (!File.Exists(setParaPath)) return;

        var ini = ParseIni(setParaPath);
        var modelName = GetIni(ini, "MOTORPARA", "MOTORNAME");
        if (string.IsNullOrWhiteSpace(modelName)) return;

        var target = await db.VacuumSettings.FirstOrDefaultAsync(x => x.ModelName == modelName, ct);
        if (target == null) return;

        // [MOTORPARA]
        if (TryGetInt(ini, "MOTORPARA", "LINENUM", out int lineNum)) target.LineNum = lineNum;

        // [SETPARA] 判定上下限
        if (TryGetDouble(ini, "SETPARA", "OPENPOWLO", out double openPowLo)) target.OpenPowerLo = openPowLo;
        if (TryGetDouble(ini, "SETPARA", "OPENPOWHI", out double openPowHi)) target.OpenPowerHi = openPowHi;
        if (TryGetDouble(ini, "SETPARA", "QHI", out double qHi)) target.QHi = qHi;
        if (TryGetDouble(ini, "SETPARA", "QLO", out double qLo)) target.QLo = qLo;
        if (TryGetDouble(ini, "SETPARA", "ETAHI", out double etaHi)) target.EfficHi = etaHi;
        if (TryGetDouble(ini, "SETPARA", "ETALO", out double etaLo)) target.EfficLo = etaLo;
        if (TryGetDouble(ini, "SETPARA", "P2HI", out double p2Hi)) target.P2Hi = p2Hi;
        if (TryGetDouble(ini, "SETPARA", "P2LO", out double p2Lo)) target.P2Lo = p2Lo;
        if (TryGetDouble(ini, "SETPARA", "VACHI", out double vacHi)) target.VacuumHi = vacHi;
        if (TryGetDouble(ini, "SETPARA", "VACLO", out double vacLo)) target.VacuumLo = vacLo;
        if (TryGetDouble(ini, "SETPARA", "P3HI", out double p3Hi)) target.P3Hi = p3Hi;
        if (TryGetDouble(ini, "SETPARA", "P3LO", out double p3Lo)) target.P3Lo = p3Lo;
        if (TryGetDouble(ini, "SETPARA", "OPENCURHI", out double curHi)) target.OpenCurHi = curHi;
        if (TryGetDouble(ini, "SETPARA", "OPENCURLO", out double curLo)) target.OpenCurLo = curLo;

        // [SETPARA] 孔径 / 电压 / NG 报警时长
        if (TryGetDouble(ini, "SETPARA", "HOSIZE", out double h1)) target.PHosize = h1;
        if (TryGetDouble(ini, "SETPARA", "OPENHOLESIZE", out double hOpen)) target.OpenHosize = hOpen;
        if (TryGetDouble(ini, "SETPARA", "HOSIZE2", out double h2)) target.PHosize2 = h2;
        if (TryGetDouble(ini, "SETPARA", "HOSIZE3", out double h3)) target.PHosize3 = h3;
        if (TryGetDouble(ini, "SETPARA", "ROTATEVOL", out double rotVol)) target.RotateVol = rotVol;
        if (TryGetInt(ini, "SETPARA", "NGTime", out int ngTime)) target.NgTime = ngTime;

        // [TESTTIME]
        if (TryGetInt(ini, "TESTTIME", "ETATIME", out int etaTime)) target.EtaTime = etaTime;
        if (TryGetInt(ini, "TESTTIME", "QTIME", out int qTime)) target.QTime = qTime;
        if (TryGetInt(ini, "TESTTIME", "VACTIME", out int vacTime)) target.VacTime = vacTime;
        if (TryGetInt(ini, "TESTTIME", "ETATIME2", out int etaTime2)) target.EtaTime2 = etaTime2;
        if (TryGetInt(ini, "TESTTIME", "ETATIME3", out int etaTime3)) target.EtaTime3 = etaTime3;

        // [QUNIT] UNIT：VB6 是 CBool(GetINI(...))，-1/1 为真、0 为假
        var unitRaw = GetIni(ini, "QUNIT", "UNIT");
        if (unitRaw != null)
        {
            target.UnitIsLiterPerSec = int.TryParse(unitRaw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out int u)
                ? u != 0
                : ParseVbBool(unitRaw, target.UnitIsLiterPerSec);
        }

        // [SETCOMBIN] 测试项组合：自 v2 起随配方走，必须同步到机型，
        // 否则导入后测试步骤仍沿用实体默认值（例如把 Eta 测试整体漏掉）。
        target.EnableOpenTest = ParseVbBool(GetIni(ini, "SETCOMBIN", "OPENTEST"), target.EnableOpenTest);
        target.EnableEta1Test = ParseVbBool(GetIni(ini, "SETCOMBIN", "ETATEST"), target.EnableEta1Test);
        target.EnableEta2Test = ParseVbBool(GetIni(ini, "SETCOMBIN", "ETATEST2"), target.EnableEta2Test);
        target.EnableEta3Test = ParseVbBool(GetIni(ini, "SETCOMBIN", "ETATEST3"), target.EnableEta3Test);
        target.EnableVacTest = ParseVbBool(GetIni(ini, "SETCOMBIN", "VACTEST"), target.EnableVacTest);

        // VB6 从不读取 OPENVOLLO / OPENVOLHI / WITIME（modMain.bas:371-404 无对应项），故不同步。
    }

    /// <summary>
    /// ChanLiang.ini 的 <c>[CL] UseSN</c> 在 VB6 里是工位级开关（所有机型共用）。
    /// 条码开关自 v2 起随配方走，因此必须显式同步到机型——
    /// 只写 <see cref="ShiftStatistics.UseSn"/> 的话，升级到 v2 之后导入的 ini 会静默失效
    /// （那条列只在 v1→v2 迁移时被回填过一次）。
    /// 必须在机型插入之后再调用，否则 dump 里的机型还查不到。
    /// </summary>
    private static async Task SyncChanLiangToModelAsync(AppDbContext db, string dir, CancellationToken ct)
    {
        var clPath = Path.Combine(dir, "ChanLiang.ini");
        if (!File.Exists(clPath)) return;

        var ini = ParseIni(clPath);
        var raw = GetIni(ini, "CL", "UseSN");
        if (raw == null) return;

        // VB6 用 "1" 表示启用；其他值（含空串）按关闭处理
        bool useBarcode = raw.Trim() == "1";

        foreach (var model in await db.VacuumSettings.ToListAsync(ct))
            model.UseBarcode = useBarcode;
    }

    private static bool TryGetDouble(Dictionary<string, Dictionary<string, string>> data, string section, string key, out double value)
    {
        value = 0;
        var raw = GetIni(data, section, key);
        return raw != null && double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetInt(Dictionary<string, Dictionary<string, string>> data, string section, string key, out int value)
    {
        value = 0;
        var raw = GetIni(data, section, key);
        return raw != null && int.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
    }

    private static Dictionary<string, Dictionary<string, string>> ParseIni(string path)
    {
        var data = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        string currentSection = string.Empty;
        Encoding enc;
        try { enc = Encoding.GetEncoding("GBK"); }
        catch { enc = Encoding.UTF8; }

        foreach (var raw in File.ReadAllLines(path, enc))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                if (!data.ContainsKey(currentSection))
                    data[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq > 0 && data.TryGetValue(currentSection, out var dict))
            {
                dict[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        return data;
    }

    private static string? GetIni(Dictionary<string, Dictionary<string, string>> data, string section, string key)
        => data.TryGetValue(section, out var s) && s.TryGetValue(key, out var v) ? v : null;

    private static bool ParseVbBool(string? raw, bool fallback)
        => raw == null ? fallback : raw.Trim() is "-1" or "1" or "true" or "True";

    private static double ParseDouble(string? raw, double fallback)
        => double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    private static int ParseInt(string? raw, int fallback)
        => int.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : fallback;
}
