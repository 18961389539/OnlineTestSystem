using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>单配方文件：只含一份配方，不携带标定档/工位设置。</summary>
public sealed record RecipeFile(int SchemaVersion, DateTime ExportedAt, VacuumModelSetting Recipe);

/// <summary>
/// 单配方导入/导出。与整包 <see cref="ConfigPackageService"/> 分开：
/// 跨工位同步一款新机种不该要求对方整包覆盖。
/// </summary>
public sealed class RecipeFileService
{
    public const int CurrentSchemaVersion = 1;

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

        var payload = new RecipeFile(CurrentSchemaVersion, DateTime.Now, model);
        string json = JsonSerializer.Serialize(payload, Options);

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 原子替换：与配置包一致，避免断电留下半截 JSON。
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), ct);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
    }

    public async Task<VacuumModelSetting> ReadAsync(string path, CancellationToken ct = default)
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

        var recipe = payload?.Recipe
            ?? throw new InvalidDataException("The selected file does not contain a recipe.");

        recipe.Id = 0;
        recipe.EnsureStepLimits();
        foreach (var limit in recipe.StepLimits)
        {
            limit.Id = 0;
            limit.ModelId = 0;
        }

        return recipe;
    }
}
