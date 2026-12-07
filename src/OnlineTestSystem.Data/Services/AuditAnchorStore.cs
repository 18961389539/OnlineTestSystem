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
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public AuditAnchorStore(string path) => Path = path;

    public string Path { get; }

    public Task<AuditAnchor?> ReadAsync(CancellationToken ct = default)
        => ReadPathAsync(Path, ct);

    /// <summary>原子写入：临时文件改名，避免断电留下半截锚定。</summary>
    public async Task WriteAsync(AuditAnchor anchor, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            string temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(anchor, JsonOptions), ct);
                File.Move(temp, Path, overwrite: true);
            }
            catch
            {
                // 改名失败时临时文件会残留；GUID 命名意味着它再也不会被用到，
                // 长期积累会在锚定目录里堆一堆垃圾（备份/诊断包都会把它们带走）。
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task CopyFromPathAsync(string sourcePath, CancellationToken ct = default)
    {
        if (!File.Exists(sourcePath))
        {
            await DeleteAsync(ct);
            return;
        }

        var anchor = await ReadPathAsync(sourcePath, ct);
        if (anchor == null)
            throw new InvalidDataException($"Audit anchor '{sourcePath}' is unreadable.");
        await WriteAsync(anchor, ct);
    }

    public async Task CopyToPathAsync(string targetPath, CancellationToken ct = default)
    {
        var anchor = await ReadAsync(ct);
        if (anchor == null && File.Exists(Path))
            throw new InvalidDataException($"Audit anchor '{Path}' is unreadable.");
        if (anchor == null)
            return;

        var target = new AuditAnchorStore(targetPath);
        await target.WriteAsync(anchor, ct);
    }

    public async Task DeleteAsync(CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            if (File.Exists(Path))
                File.Delete(Path);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public static async Task<AuditAnchor?> ReadPathAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string json = await File.ReadAllTextAsync(path, ct);
            return JsonSerializer.Deserialize<AuditAnchor>(json, JsonOptions);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
