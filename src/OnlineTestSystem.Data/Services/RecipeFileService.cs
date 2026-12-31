using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>单配方文件：只含一份配方，不携带标定档/工位设置。</summary>
public sealed record RecipeFile(int SchemaVersion, DateTime ExportedAt, VacuumModelSetting Recipe);

/// <summary>
/// 单配方导入/导出。与整包 <see cref="ConfigPackageService"/> 分开：
/// 跨工位同步一款新机种不该要求对方整包覆盖。
/// <para>
/// 同时支持 JSON（*.json）与 Excel（*.xlsx），按文件扩展名自动分派。
/// Excel 用反射导出 <see cref="VacuumModelSetting"/> 的全部可持久化标量字段与
/// <see cref="ModelStepLimit"/> 分步限值，新增配方字段不会再因为漏写映射表而静默丢失。
/// </para>
/// </summary>
public sealed class RecipeFileService
{
    public const int CurrentSchemaVersion = 1;

    private const string ExcelFormatTag = "OnlineTestSystem.Recipe";
    private const string RecipeSheet = "Recipe";
    private const string StepLimitsSheet = "StepLimits";
    private const string MetaSheet = "Meta";
    private const string ParamHeader = "Parameter";
    private const string ValueHeader = "Value";
    private const string TypeHeader = "Type";
    private const string HintHeader = "Hint";
    private const string StepHeader = "Step";

    private static readonly PropertyInfo[] RecipeProperties =
        GetScalarProperties<VacuumModelSetting>(nameof(VacuumModelSetting.Id),
            nameof(VacuumModelSetting.AddTime), nameof(VacuumModelSetting.StepLimits));

    private static readonly PropertyInfo[] StepLimitProperties =
        GetScalarProperties<ModelStepLimit>(nameof(ModelStepLimit.Id),
            nameof(ModelStepLimit.ModelId), nameof(ModelStepLimit.Model));

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IDbContextFactory<AppDbContext> _factory;

    public RecipeFileService(IDbContextFactory<AppDbContext> factory)
    {
        _factory = factory;
    }

    public async Task ExportAsync(string modelName, string path, CancellationToken ct = default)
    {
        var model = await LoadRecipeForExportAsync(modelName, ct);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (IsExcel(path))
        {
            // ClosedXML 按扩展名判断格式，临时文件也必须以 .xlsx 结尾。
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".xlsx";
            try
            {
                await Task.Run(() => WriteExcel(model, temp), ct);
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
            return;
        }

        var payload = new RecipeFile(CurrentSchemaVersion, DateTime.Now, model);
        string json = JsonSerializer.Serialize(payload, Options);
        string jsonTemp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(jsonTemp, json, new UTF8Encoding(false), ct);
            File.Move(jsonTemp, path, overwrite: true);
        }
        catch
        {
            TryDelete(jsonTemp);
            throw;
        }
    }

    public async Task<VacuumModelSetting> ReadAsync(string path, CancellationToken ct = default)
    {
        VacuumModelSetting recipe = IsExcel(path)
            ? await Task.Run(() => ReadExcel(path), ct)
            : await ReadJsonAsync(path, ct);

        recipe.Id = 0;
        recipe.EnsureStepLimits();
        foreach (var limit in recipe.StepLimits)
        {
            limit.Id = 0;
            limit.ModelId = 0;
        }

        return recipe;
    }

    private async Task<VacuumModelSetting> LoadRecipeForExportAsync(string modelName, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var model = await db.VacuumSettings.AsNoTracking()
            .Include(x => x.StepLimits)
            .FirstOrDefaultAsync(x => x.ModelName == modelName, ct)
            ?? throw new InvalidOperationException($"Recipe '{modelName}' does not exist.");

        model.Id = 0;
        model.EnsureStepLimits();
        foreach (var limit in model.StepLimits)
        {
            limit.Id = 0;
            limit.ModelId = 0;
        }
        return model;
    }

    private static async Task<VacuumModelSetting> ReadJsonAsync(string path, CancellationToken ct)
    {
        string json = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        RecipeFile? payload;
        try
        {
            payload = JsonSerializer.Deserialize<RecipeFile>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The selected file is not a valid recipe file.", ex);
        }

        return payload?.Recipe
            ?? throw new InvalidDataException("The selected file does not contain a recipe.");
    }

    private static bool IsExcel(string path)
    {
        string ext = Path.GetExtension(path);
        return string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
               || string.Equals(ext, ".xlsm", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    // ── Excel 写入 ────────────────────────────────────────────────────────

    private static void WriteExcel(VacuumModelSetting model, string path)
    {
        using var wb = new XLWorkbook();

        var meta = wb.Worksheets.Add(MetaSheet);
        meta.Cell(1, 1).Value = "Format";
        meta.Cell(1, 2).Value = ExcelFormatTag;
        meta.Cell(2, 1).Value = "SchemaVersion";
        meta.Cell(2, 2).Value = CurrentSchemaVersion;
        meta.Cell(3, 1).Value = "ExportedAt";
        meta.Cell(3, 2).Value = DateTime.Now.ToString("o", CultureInfo.InvariantCulture);
        meta.Range(1, 1, 1, 2).Style.Font.Bold = true;
        meta.Column(1).Width = 20;
        meta.Column(2).Width = 36;

        var sheet = wb.Worksheets.Add(RecipeSheet);
        WriteHeader(sheet, [ParamHeader, ValueHeader, TypeHeader, HintHeader]);
        for (int i = 0; i < RecipeProperties.Length; i++)
        {
            var prop = RecipeProperties[i];
            int row = i + 2;
            sheet.Cell(row, 1).Value = prop.Name;
            WriteCellValue(sheet.Cell(row, 2), prop.GetValue(model), prop.PropertyType);
            Type scalar = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
            sheet.Cell(row, 3).Value = scalar.Name;
            sheet.Cell(row, 4).Value = FormatHint(scalar);
        }
        FormatSheet(sheet, [26, 26, 12, 46]);

        var limits = wb.Worksheets.Add(StepLimitsSheet);
        string[] limitHeaders = [StepHeader, .. StepLimitProperties.Select(p => p.Name)];
        WriteHeader(limits, limitHeaders);
        int limitRow = 2;
        foreach (var limit in model.StepLimits)
        {
            limits.Cell(limitRow, 1).Value = limit.Step;
            for (int i = 0; i < StepLimitProperties.Length; i++)
            {
                var prop = StepLimitProperties[i];
                WriteCellValue(limits.Cell(limitRow, i + 2), prop.GetValue(limit), prop.PropertyType);
            }
            limitRow++;
        }
        FormatSheet(limits, [16, .. StepLimitProperties.Select(_ => 13)]);

        wb.SaveAs(path);
    }

    private static void WriteHeader(IXLWorksheet sheet, string[] headers)
    {
        for (int c = 0; c < headers.Length; c++)
            sheet.Cell(1, c + 1).Value = headers[c];
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#EFF2F7");
        sheet.SheetView.FreezeRows(1);
    }

    private static void FormatSheet(IXLWorksheet sheet, double[] widths)
    {
        for (int c = 0; c < widths.Length; c++)
            sheet.Column(c + 1).Width = widths[c];
    }

    private static void WriteCellValue(IXLCell cell, object? value, Type propertyType)
    {
        if (value == null) return;

        Type scalar = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        if (scalar == typeof(double))
        {
            cell.Value = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            cell.Style.NumberFormat.Format = "0.##########";
        }
        else if (scalar == typeof(int))
        {
            cell.Value = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        else if (scalar == typeof(bool))
        {
            cell.Value = (bool)value;
        }
        else
        {
            // 字符串与枚举统一写文本，避免 Excel 把机型名/条码/枚举名当公式或数值转换。
            cell.Value = value.ToString() ?? string.Empty;
        }
    }

    private static string FormatHint(Type scalar)
    {
        if (scalar == typeof(bool)) return "true / false";
        if (scalar.IsEnum) return string.Join(", ", Enum.GetNames(scalar));
        if (scalar == typeof(double)) return "number";
        if (scalar == typeof(int)) return "integer";
        return "text";
    }

    // ── Excel 读取 ────────────────────────────────────────────────────────

    private static VacuumModelSetting ReadExcel(string path)
    {
        XLWorkbook wb;
        try
        {
            wb = new XLWorkbook(path);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            throw new InvalidDataException("The selected file is not a valid Excel recipe file.", ex);
        }

        using (wb)
        {
            ValidateMeta(wb);

            if (!wb.Worksheets.TryGetWorksheet(RecipeSheet, out var sheet))
                throw new InvalidDataException(
                    $"The selected Excel file is not a recipe: missing '{RecipeSheet}' worksheet.");

            var headers = ReadHeaders(sheet);
            if (!headers.TryGetValue(1, out string? first) || !Eq(first, ParamHeader)
                || !headers.TryGetValue(2, out string? second) || !Eq(second, ValueHeader))
            {
                throw new InvalidDataException(
                    $"The '{RecipeSheet}' worksheet must start with '{ParamHeader}' and '{ValueHeader}' columns.");
            }

            var known = RecipeProperties.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var recipe = new VacuumModelSetting();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();

            foreach (var row in sheet.RowsUsed().Skip(1))
            {
                string name = row.Cell(1).GetString().Trim();
                if (name.Length == 0) continue;
                if (!known.TryGetValue(name, out var prop))
                {
                    unknown.Add(name);
                    continue;
                }
                if (!seen.Add(name))
                    throw new InvalidDataException($"Duplicate recipe parameter '{name}'.");

                SetPropertyFromCell(recipe, prop, row.Cell(2));
            }

            // 未知字段必须报错而不是忽略：旧版程序导入新版导出的 Excel 时，
            // 静默丢掉新参数比直接拒绝更危险（现场会以为导入成功）。
            if (unknown.Count > 0)
                throw new InvalidDataException(
                    $"Unsupported recipe parameter(s): {string.Join(", ", unknown)}. Please upgrade the software.");

            if (!seen.Contains(nameof(VacuumModelSetting.ModelName))
                || string.IsNullOrWhiteSpace(recipe.ModelName))
            {
                throw new InvalidDataException(
                    $"The '{RecipeSheet}' worksheet does not contain a valid '{nameof(VacuumModelSetting.ModelName)}'.");
            }

            ReadStepLimits(wb, recipe);
            return recipe;
        }
    }

    private static void ValidateMeta(XLWorkbook wb)
    {
        if (!wb.Worksheets.TryGetWorksheet(MetaSheet, out var meta)) return;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in meta.RowsUsed())
        {
            string key = row.Cell(1).GetString().Trim();
            if (key.Length > 0) map[key] = row.Cell(2).GetString().Trim();
        }

        if (map.TryGetValue("Format", out string? format) && format != ExcelFormatTag)
            throw new InvalidDataException("The selected Excel file is not a recipe file.");
        if (map.TryGetValue("SchemaVersion", out string? version)
            && int.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            && parsed > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"The recipe file uses schema version {parsed}, which is newer than {CurrentSchemaVersion}. Please upgrade the software.");
        }
    }

    /// <summary>校验表头连续覆盖所有已用列，防止空表头列里的数据被静默忽略。</summary>
    private static Dictionary<int, string> ReadHeaders(IXLWorksheet sheet)
    {
        var headers = new Dictionary<int, string>();
        var usedColumns = sheet.ColumnsUsed().ToList();
        if (usedColumns.Count == 0) return headers;

        int lastColumn = usedColumns.Max(c => c.ColumnNumber());
        for (int c = 1; c <= lastColumn; c++)
        {
            string text = sheet.Row(1).Cell(c).GetString().Trim();
            if (text.Length > 0) headers[c] = text;
            else if (sheet.Column(c).CellsUsed().Any(cell => cell.Address.RowNumber > 1))
            {
                throw new InvalidDataException(
                    $"The '{sheet.Name}' worksheet has a column {c} with data but no header.");
            }
        }
        return headers;
    }

    private static void ReadStepLimits(XLWorkbook wb, VacuumModelSetting recipe)
    {
        if (!wb.Worksheets.TryGetWorksheet(StepLimitsSheet, out var sheet)) return;

        var headers = ReadHeaders(sheet);
        if (!headers.Values.Any(h => Eq(h, StepHeader)))
            throw new InvalidDataException(
                $"The '{StepLimitsSheet}' worksheet must contain a '{StepHeader}' column.");

        var known = StepLimitProperties.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var stepColumn = headers.First(kv => Eq(kv.Value, StepHeader)).Key;

        foreach (var row in sheet.RowsUsed().Skip(1))
        {
            string step = row.Cell(stepColumn).GetString().Trim();
            if (step.Length == 0) continue;

            var limit = recipe.StepLimits.FirstOrDefault(
                x => string.Equals(x.Step, step, StringComparison.OrdinalIgnoreCase));
            if (limit == null)
            {
                limit = new ModelStepLimit { Step = step };
                recipe.StepLimits.Add(limit);
            }

            foreach (var (col, header) in headers)
            {
                if (col == stepColumn) continue;
                if (!known.TryGetValue(header, out var prop))
                    throw new InvalidDataException(
                        $"Unsupported step limit column '{header}' in '{StepLimitsSheet}'. Please upgrade the software.");
                SetPropertyFromCell(limit, prop, row.Cell(col));
            }
        }
    }

    private static void SetPropertyFromCell(object target, PropertyInfo prop, IXLCell cell)
    {
        string raw = cell.GetString().Trim();
        Type? underlying = Nullable.GetUnderlyingType(prop.PropertyType);
        Type scalar = underlying ?? prop.PropertyType;

        if (raw.Length == 0)
        {
            if (scalar == typeof(string)) prop.SetValue(target, string.Empty);
            else if (underlying != null) prop.SetValue(target, null);
            else throw new InvalidDataException($"Recipe parameter '{prop.Name}' is empty.");
            return;
        }

        try
        {
            if (scalar == typeof(string))
            {
                prop.SetValue(target, raw);
            }
            else if (scalar == typeof(bool))
            {
                if (raw.Equals("true", StringComparison.OrdinalIgnoreCase)
                    || raw.Equals("1", StringComparison.Ordinal))
                    prop.SetValue(target, true);
                else if (raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                         || raw.Equals("0", StringComparison.Ordinal))
                    prop.SetValue(target, false);
                else
                    throw new FormatException("Expected true or false.");
            }
            else if (scalar == typeof(int))
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
                    throw new FormatException("Expected an integer.");
                prop.SetValue(target, i);
            }
            else if (scalar == typeof(double))
            {
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                    || !double.IsFinite(d))
                    throw new FormatException("Expected a finite number.");
                prop.SetValue(target, d);
            }
            else if (scalar.IsEnum)
            {
                if (!Enum.TryParse(scalar, raw, ignoreCase: true, out object? e) || !Enum.IsDefined(scalar, e!))
                    throw new FormatException($"Expected one of: {FormatHint(scalar)}.");
                prop.SetValue(target, e);
            }
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidCastException)
        {
            throw new InvalidDataException(
                $"Invalid value '{raw}' for recipe parameter '{prop.Name}': {ex.Message}", ex);
        }
    }

    private static bool Eq(string? a, string b)
        => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    private static PropertyInfo[] GetScalarProperties<T>(params string[] exclude)
        => typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                        && IsScalar(p.PropertyType)
                        && !p.IsDefined(typeof(JsonIgnoreAttribute), inherit: true)
                        && !p.IsDefined(typeof(System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute), inherit: true)
                        && !exclude.Contains(p.Name, StringComparer.Ordinal))
            .OrderBy(p => p.MetadataToken)
            .ToArray();

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(string) || type == typeof(double) || type == typeof(int)
               || type == typeof(bool) || type.IsEnum;
    }
}
