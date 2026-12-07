using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Data.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 数据库维护调度：应用运行期间每小时检查一次自动备份是否到期。
/// 只在启动时检查一次是不够的——工控机可能连续运行数周不重启，备份会长期缺失。
/// </summary>
public sealed class DatabaseMaintenanceService : IAsyncDisposable
{
    private readonly DatabaseBackupService _backup;
    private readonly OnlineTestRepository _repo;
    private readonly TimeSpan _checkInterval;
    private readonly TimeSpan? _backupInterval;
    private readonly string _exportRoot;

    private CancellationTokenSource? _cts;
    private Task? _loop;

    public DatabaseMaintenanceService(
        DatabaseBackupService backup,
        OnlineTestRepository repo,
        TimeSpan? checkInterval = null,
        TimeSpan? backupInterval = null,
        string? exportRoot = null)
    {
        _backup = backup;
        _repo = repo;
        _checkInterval = checkInterval ?? TimeSpan.FromHours(1);
        _backupInterval = backupInterval;
        _exportRoot = exportRoot ?? App.ExportDirectory;
    }

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <summary>立即执行一次维护检查；返回本次生成的备份路径，未到期或关闭自动备份时为 null。</summary>
    public async Task<string?> RunOnceAsync(CancellationToken ct = default)
    {
        var settings = await _repo.GetRuntimeSettingsAsync(ct);
        if (!settings.AutoBackup) return null;

        string directory = DatabaseBackupService.ResolveDirectory(settings.BackupDirectory, _exportRoot);
        TimeSpan interval = _backupInterval
                            ?? TimeSpan.FromHours(Math.Clamp(settings.BackupIntervalHours, 1, 168));
        string? path = await _backup.AutoBackupIfDueAsync(directory, settings.BackupRetention, interval, ct);
        if (path != null)
        {
            Log.Information("Scheduled database backup created: {Path}", path);
            if (_backup.LastBackupWarning != null)
                Log.Warning("Scheduled database backup has no audit anchor sidecar: {Warning}", _backup.LastBackupWarning);
            if (_backup.LastPruneFailedCount > 0)
                Log.Warning("Scheduled backup retention could not delete {Count} old backup(s); they may be locked or read-only",
                    _backup.LastPruneFailedCount);
        }
        return path;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Scheduled database maintenance failed");
            }

            try
            {
                await Task.Delay(_checkInterval, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task StopAsync()
    {
        if (_cts == null) return;
        _cts.Cancel();
        if (_loop != null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    public ValueTask DisposeAsync()
        => new(StopAsync());
}
