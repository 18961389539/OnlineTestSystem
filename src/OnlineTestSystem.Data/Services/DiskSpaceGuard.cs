using Microsoft.EntityFrameworkCore;
using OnlineTestSystem.Data.Db;

namespace OnlineTestSystem.Data.Services;

/// <summary>一块受监控磁盘的可用空间快照。</summary>
public sealed record DiskSpaceEntry(
    string PurposeKey,
    string Path,
    long AvailableBytes,
    long TotalBytes,
    long MinimumBytes,
    bool IsLow)
{
    public double AvailableGb => AvailableBytes / 1024.0 / 1024 / 1024;
    public double TotalGb => TotalBytes / 1024.0 / 1024 / 1024;
    public double UsagePercent => TotalBytes <= 0 ? 0 : (TotalBytes - AvailableBytes) * 100.0 / TotalBytes;
}

/// <summary>开测前的磁盘保障评估。CanStartTest=false 时必须阻断生产并明确报警。</summary>
public sealed record DiskSpaceAssessment(
    bool CanStartTest,
    IReadOnlyList<DiskSpaceEntry> Entries,
    string? BlockingReasonKey,
    string? BlockingDetail)
{
    public DiskSpaceEntry? LowestAvailable => Entries
        .Where(x => x.AvailableBytes >= 0)
        .OrderBy(x => x.AvailableBytes)
        .FirstOrDefault();
}

/// <summary>
/// 磁盘空间闸门：生产前检查数据库目录与待补存目录所在的磁盘。
///
/// 为什么在「开测前」拦：数据库写不进去时，结果只能进待补存队列；如果连待补存盘也满了，
/// 这台设备的测量结果就没有任何可靠落点。此时继续生产等于生产「无法追溯的数据」，
/// 所以宁可停机报警，也不允许无保障生产。
/// </summary>
public sealed class DiskSpaceGuard
{
    public const long DefaultMinimumFreeBytes = 1024L * 1024 * 1024; // 1 GB

    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly PendingResultStore _pending;
    private readonly long _minimumFreeBytes;

    public DiskSpaceGuard(
        IDbContextFactory<AppDbContext> factory,
        PendingResultStore pending,
        long minimumFreeBytes = DefaultMinimumFreeBytes)
    {
        _factory = factory;
        _pending = pending;
        _minimumFreeBytes = Math.Max(0, minimumFreeBytes);
    }

    public long MinimumFreeBytes => _minimumFreeBytes;

    /// <summary>同步评估，供开测按钮即时拦截（DriveInfo 本身是同步 API）。</summary>
    public DiskSpaceAssessment Assess()
    {
        string databasePath = ResolveDatabasePath();
        var entries = new List<DiskSpaceEntry>
        {
            Evaluate("StoragePurposeDatabase", databasePath),
            Evaluate("StoragePurposePending", _pending.DirectoryPath)
        };

        var blocking = entries.FirstOrDefault(x => x.IsLow && x.PurposeKey == "StoragePurposeDatabase")
                       ?? entries.FirstOrDefault(x => x.IsLow && x.PurposeKey == "StoragePurposePending");

        return blocking == null
            ? new DiskSpaceAssessment(true, entries, null, null)
            : new DiskSpaceAssessment(false, entries, "MsgDiskSpaceLow",
                $"{blocking.Path} · {blocking.AvailableGb:0.00} GB free / {_minimumFreeBytes / 1024.0 / 1024 / 1024:0.00} GB required");
    }

    public async Task<DiskSpaceAssessment> AssessAsync(CancellationToken ct = default)
    {
        // 数据库路径解析需要一次短生命周期连接；实际测量仍是 DriveInfo 同步调用。
        await using var db = await _factory.CreateDbContextAsync(ct);
        _ = db.Database.GetDbConnection().DataSource;
        return Assess();
    }

    /// <summary>返回指定路径所在磁盘的剩余字节；路径不可解析/盘未就绪时返回 -1（不阻断，由调用方决定）。</summary>
    public static long GetAvailableBytes(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return -1;
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root)) return -1;

            // UNC 路径（\\server\share\...）用 DriveInfo 可能抛异常，退化为 -1 并记录在报告中。
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch
        {
            return -1;
        }
    }

    public static long GetTotalBytes(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return -1;
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root)) return -1;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.TotalSize : -1;
        }
        catch
        {
            return -1;
        }
    }

    private DiskSpaceEntry Evaluate(string purposeKey, string path)
    {
        long available = GetAvailableBytes(path);
        long total = GetTotalBytes(path);
        bool low = available >= 0 && _minimumFreeBytes > 0 && available < _minimumFreeBytes;
        return new DiskSpaceEntry(purposeKey, path, available, total, _minimumFreeBytes, low);
    }

    private string ResolveDatabasePath()
    {
        try
        {
            using var db = _factory.CreateDbContext();
            return db.Database.GetDbConnection().DataSource ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}