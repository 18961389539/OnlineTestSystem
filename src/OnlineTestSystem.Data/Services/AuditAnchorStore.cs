using System.Text.Json;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 审计锚定文件：独立于数据库保存链头与清理基线。
/// 修改或删除数据库里的历史审计会与这里的链头/基线对不上。
/// 删掉锚定文件只能说明“未锚定”，不能伪造出匹配的旧链头。
/// </summary>
public sealed record AuditAnchor(
    int LastId,
    string LastHash,
    DateTime Timestamp,
    int BaselineId = 0,
    string BaselineHash = "");

public sealed class AuditAnchorStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AuditAnchorStore(string path) => Path = path;

    public string Path { get; }

    public async Task<AuditAnchor?> ReadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(Path)) return null;
        try
        {
            string json = await File.ReadAllTextAsync(Path, ct);
            return JsonSerializer.Deserialize<AuditAnchor>(json, JsonOptions);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>原子写入：临时文件改名，避免断电留下半截锚定。</summary>
    public async Task WriteAsync(AuditAnchor anchor, CancellationToken ct = default)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(anchor, JsonOptions), ct);
        File.Move(temp, Path, overwrite: true);
    }
}
