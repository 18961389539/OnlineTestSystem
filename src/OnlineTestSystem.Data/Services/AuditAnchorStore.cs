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

/// <summary>锚定文件的读取结果。**必须区分「没有锚定」与「锚定读不出来」**：
/// 后者往往是有人动了手脚或文件损坏，把它当成「未锚定」直接重写一份新锚定，
/// 等于用当前库的链头给被篡改的历史背书。</summary>
public enum AuditAnchorReadStatus
{
    /// <summary>文件不存在 —— 确实没有锚定（首次启动、被彻底删除）。</summary>
    Missing,

    /// <summary>读到了可用的锚定。</summary>
    Ok,

    /// <summary>文件存在但读不出来（损坏、权限、半截写入）—— 不能当作「未锚定」。</summary>
    Unreadable
}

public sealed record AuditAnchorReadResult(AuditAnchorReadStatus Status, AuditAnchor? Anchor, string? Problem)
{
    public static AuditAnchorReadResult Missing() => new(AuditAnchorReadStatus.Missing, null, null);
    public static AuditAnchorReadResult Ok(AuditAnchor anchor) => new(AuditAnchorReadStatus.Ok, anchor, null);
    public static AuditAnchorReadResult Unreadable(string problem) => new(AuditAnchorReadStatus.Unreadable, null, problem);

    public bool IsUnreadable => Status == AuditAnchorReadStatus.Unreadable;
}

public sealed class AuditAnchorStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public AuditAnchorStore(string path) => Path = path;

    public string Path { get; }

    public void Dispose() => _writeGate.Dispose();

    public Task<AuditAnchor?> ReadAsync(CancellationToken ct = default)
        => ReadPathAsync(Path, ct);

    /// <summary>带状态读取；需要区分「没有」与「坏了」的场景一律用这个。</summary>
    public Task<AuditAnchorReadResult> ReadDetailedAsync(CancellationToken ct = default)
        => ReadPathDetailedAsync(Path, ct);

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
        var read = await ReadPathDetailedAsync(sourcePath, ct);
        if (read.Status == AuditAnchorReadStatus.Missing)
        {
            await DeleteAsync(ct);
            return;
        }

        if (read.IsUnreadable)
            throw new InvalidDataException($"Audit anchor '{sourcePath}' is unreadable: {read.Problem}");
        await WriteAsync(read.Anchor!, ct);
    }

    public async Task CopyToPathAsync(string targetPath, CancellationToken ct = default)
    {
        var read = await ReadDetailedAsync(ct);
        if (read.IsUnreadable)
            throw new InvalidDataException($"Audit anchor '{Path}' is unreadable: {read.Problem}");
        if (read.Status == AuditAnchorReadStatus.Missing)
            return;

        var target = new AuditAnchorStore(targetPath);
        try
        {
            await target.WriteAsync(read.Anchor!, ct);
        }
        finally
        {
            // 临时实例也要释放：_writeGate 一旦被 WaitAsync 用过就会持有内核 WaitHandle，
            // 备份/恢复每次调一次 CopyToPath 都漏一个句柄，长期运行会堆到进程句柄上限。
            target.Dispose();
        }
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
        => (await ReadPathDetailedAsync(path, ct)).Anchor;

    /// <summary>
    /// 读取锚定并区分三种结果。调用方**不要**把 <see cref="AuditAnchorReadStatus.Unreadable"/>
    /// 当成「未锚定」——那会把「有人改了历史并破坏锚定」洗成「这台机器从来没锚定过」。
    /// </summary>
    public static async Task<AuditAnchorReadResult> ReadPathDetailedAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return AuditAnchorReadResult.Missing();

        try
        {
            string json = await File.ReadAllTextAsync(path, ct);
            var anchor = JsonSerializer.Deserialize<AuditAnchor>(json, JsonOptions);
            return anchor == null
                ? AuditAnchorReadResult.Unreadable("the file deserialised to null (empty or literal null)")
                : AuditAnchorReadResult.Ok(anchor);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            // 检查与读取之间被删掉：确实没有锚定。
            return AuditAnchorReadResult.Missing();
        }
        catch (Exception ex) when (ex is IOException
                                       or JsonException
                                       or UnauthorizedAccessException
                                       or NotSupportedException
                                       or ArgumentException)
        {
            return AuditAnchorReadResult.Unreadable($"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
