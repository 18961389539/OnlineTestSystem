using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>归档月份选项（只列出已经完整结束的月份）。</summary>
public sealed record MaintenanceMonthOption(DateTime MonthStart, string Label);

/// <summary>清理预览项：确认前只列出文件，不执行删除。</summary>
public sealed record BackupCleanupItem(
    string FileName,
    string FullPath,
    long SizeBytes,
    string SizeText,
    DateTime LastWriteTime);

/// <summary>
/// 数据库维护中心：把「数据库大小、记录量、磁盘空间、备份、恢复演练、归档、清理」集中在一页。
///
/// 设计口径：
/// · 所有写操作都需要 Maintenance 权限并在执行前二次确认；
/// · 归档/清理一律先预览再执行，预览中明确条数与预计释放空间；
/// · 恢复演练只操作副本，不覆盖生产库；真正整库恢复仍在设备运维页执行并重启应用。
/// </summary>
public partial class DatabaseMaintenanceViewModel : ObservableObject
{
    private readonly OnlineTestRepository _repo;
    private readonly DatabaseBackupService _backup;
    private readonly DatabaseRestoreService? _restore;
    private readonly DatabaseArchiveService _archive;
    private readonly DatabaseIntegrityService _integrity;
    private readonly MaintenanceStateStore _state;
    private readonly DiskSpaceGuard _disk;
    private readonly TestEngine _engine;
    private readonly AuditLogger? _audit;

    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public ObservableCollection<BackupFileItem> Backups { get; } = new();
    public ObservableCollection<ArchiveManifestEntry> Archives { get; } = new();
    public ObservableCollection<MaintenanceMonthOption> ArchiveMonths { get; } = new();
    public ObservableCollection<BackupCleanupItem> CleanupCandidates { get; } = new();

    [ObservableProperty] private string _databasePath = string.Empty;
    [ObservableProperty] private string _databaseSizeText = "—";
    [ObservableProperty] private string _totalRecordsText = "—";
    [ObservableProperty] private string _todayNewRecordsText = "—";
    [ObservableProperty] private string _freeSpaceText = "—";
    [ObservableProperty] private string _estimatedRemainingDaysText = "—";
    [ObservableProperty] private string _lastBackupText = "—";
    [ObservableProperty] private string _lastRestoreVerificationText = "—";
    [ObservableProperty] private string _lastIntegrityCheckText = "—";
    [ObservableProperty] private string _curveDataSizeText = "—";
    [ObservableProperty] private string _archiveStatusText = "—";
    [ObservableProperty] private string _diskWarningText = string.Empty;
    public bool HasDiskWarning => !string.IsNullOrWhiteSpace(DiskWarningText);

    [ObservableProperty] private bool _autoBackup = true;
    [ObservableProperty] private int _backupRetention = 14;
    [ObservableProperty] private int _backupIntervalHours = 24;
    [ObservableProperty] private string _backupDirectory = string.Empty;

    [ObservableProperty] private BackupFileItem? _selectedBackup;
    [ObservableProperty] private ArchiveManifestEntry? _selectedArchive;
    [ObservableProperty] private MaintenanceMonthOption? _selectedArchiveMonth;
    [ObservableProperty] private bool _archiveDeleteSource = true;
    [ObservableProperty] private DateTime _restoreFromDate = DateTime.Today.AddDays(-30);
    [ObservableProperty] private DateTime _restoreToDate = DateTime.Today;

    [ObservableProperty] private string _archivePreviewText = string.Empty;
    [ObservableProperty] private string _restorePreviewText = string.Empty;
    [ObservableProperty] private string _cleanupPreviewText = string.Empty;
    [ObservableProperty] private bool _hasArchivePreview;
    [ObservableProperty] private bool _hasRestorePreview;
    [ObservableProperty] private bool _hasCleanupPreview;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = string.Empty;

    private ArchivePreview? _lastArchivePreview;
    private ArchiveRestorePreview? _lastRestorePreview;

    public DatabaseMaintenanceViewModel(
        OnlineTestRepository repo,
        DatabaseBackupService backup,
        DatabaseArchiveService archive,
        DatabaseIntegrityService integrity,
        MaintenanceStateStore state,
        DiskSpaceGuard disk,
        TestEngine engine,
        DatabaseRestoreService? restore = null,
        AuditLogger? audit = null)
    {
        _repo = repo;
        _backup = backup;
        _archive = archive;
        _integrity = integrity;
        _state = state;
        _disk = disk;
        _engine = engine;
        _restore = restore;
        _audit = audit;
    }

    public async Task ActivateAsync()
    {
        BuildArchiveMonths();
        await LoadAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var settings = await _repo.GetRuntimeSettingsAsync();
            AutoBackup = settings.AutoBackup;
            BackupRetention = settings.BackupRetention;
            BackupIntervalHours = settings.BackupIntervalHours;
            BackupDirectory = settings.BackupDirectory;

            var info = await _backup.GetInfoAsync();
            DatabasePath = info.Path;
            DatabaseSizeText = info.SizeText;

            var metrics = await _integrity.GetMetricsAsync();
            TotalRecordsText = metrics.TotalRecords.ToString("N0", CultureInfo.InvariantCulture);
            TodayNewRecordsText = metrics.TodayNewRecords.ToString("N0", CultureInfo.InvariantCulture);
            EstimatedRemainingDaysText = BuildEstimatedDays(metrics, info.SizeBytes);

            var disk = _disk.Assess();
            var lowest = disk.LowestAvailable;
            FreeSpaceText = lowest == null || lowest.AvailableBytes < 0
                ? "—"
                : Loc.F("MsgMaintenanceFreeSpace", "{0:0.0} GB free of {1:0.0} GB", lowest.AvailableGb, lowest.TotalGb);
            DiskWarningText = disk.CanStartTest
                ? string.Empty
                : Loc.F("MsgDiskSpaceLowBody",
                    "Low disk space: {0:0.00} GB free at {1}. Production is blocked until space is freed.",
                    lowest?.AvailableGb ?? 0, lowest?.Path ?? "-");

            var backups = DatabaseBackupService.ListBackups(GetBackupDirectory());
            Backups.Clear();
            foreach (var file in backups.Take(30))
                Backups.Add(new BackupFileItem(
                    file.Name,
                    file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    FormatSize(file.Length),
                    file.FullName));
            LastBackupText = backups.Count > 0 ? backups[0].LastWriteTime.ToString("yyyy-MM-dd HH:mm") : "—";

            var state = _state.Read();
            LastRestoreVerificationText = state.LastRestoreVerificationAt is { } restoreAt
                ? Loc.F("MsgMaintenanceVerifiedAt", "{0:yyyy-MM-dd HH:mm} · {1}", restoreAt, state.LastRestoreVerificationResult)
                : "—";
            LastIntegrityCheckText = state.LastIntegrityCheckAt is { } checkAt
                ? Loc.F("MsgMaintenanceCheckedAt", "{0:yyyy-MM-dd HH:mm} · {1}", checkAt, state.LastIntegrityCheckResult)
                : "—";

            // 原始曲线归档占用：数据库保存索引/摘要，明细压缩文件存放在归档目录。
            long curveBytes = await _repo.GetTestRunArchiveBytesAsync();
            CurveDataSizeText = curveBytes > 0
                ? FormatSize(curveBytes)
                : Loc.T("MsgCurveDataNotStored", "0 B");

            Archives.Clear();
            foreach (var entry in _archive.ListArchives())
                Archives.Add(entry);
            ArchiveStatusText = Archives.Count == 0
                ? Loc.T("MsgArchiveNone", "No archives yet")
                : Loc.F("MsgArchiveSummary", "{0} archived month(s), latest {1}", Archives.Count, Archives[0].Month);

            StatusText = Loc.F("MsgMaintenanceRefreshedAt", "Updated {0:HH:mm:ss}", DateTime.Now);
            OnPropertyChanged(nameof(HasDiskWarning));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Database maintenance refresh failed");
            StatusText = Loc.F("MsgMaintenanceRefreshFailed", "Refresh failed: {0}", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string BuildEstimatedDays(DatabaseMetrics metrics, long databaseBytes)
    {
        if (metrics.TotalRecords <= 0 || metrics.Last30DaysRecords <= 0 || databaseBytes <= 0) return "—";
        double averagePerDay = metrics.Last30DaysRecords / 30.0;
        double bytesPerRecord = databaseBytes / (double)metrics.TotalRecords;
        double dailyGrowthBytes = averagePerDay * bytesPerRecord;
        var lowest = _disk.Assess().LowestAvailable;
        if (dailyGrowthBytes <= 0 || lowest == null || lowest.AvailableBytes < 0) return "—";

        double days = lowest.AvailableBytes / dailyGrowthBytes;
        return Loc.F("MsgMaintenanceEstimatedDays", "~{0:0} days", days);
    }

    // ── 备份 ────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_engine.IsTesting)
        {
            UiNotifier.Warning(Loc.T("MsgBackupTesting", "Cannot back up while a test is running."));
            return;
        }

        IsBusy = true;
        try
        {
            string directory = GetBackupDirectory();
            long free = DiskSpaceGuard.GetAvailableBytes(directory);
            if (free >= 0 && free < DiskSpaceGuard.DefaultMinimumFreeBytes / 4)
            {
                UiNotifier.Error(Loc.F("MsgBackupDiskLow",
                    "Backup target disk has only {0:0.00} GB free. Free space before backing up.", free / 1024.0 / 1024 / 1024));
                return;
            }

            var settings = await _repo.GetRuntimeSettingsAsync();
            string path = await _backup.BackupAsync(directory);
            var prune = DatabaseBackupService.PruneDetailed(directory, settings.BackupRetention);
            await LoadAsync();
            UiNotifier.Success(Loc.F("MsgBackupDone", "Backup created: {0}", Path.GetFileName(path)));

            if (prune.HasFailures)
                UiNotifier.Warning(Loc.F("MsgBackupPruneSkipped",
                    "Backup created, but {0} old backup(s) could not be deleted (locked or read-only). Retention is not applied to them.",
                    prune.Failed));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.DatabaseBackup, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Maintenance backup failed");
            UiNotifier.Error(Loc.F("MsgBackupFailed", "Backup failed: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task VerifySelectedBackupAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_restore == null)
        {
            UiNotifier.Warning(Loc.T("MsgRestoreUnavailable", "Restore verification is not available."));
            return;
        }
        if (SelectedBackup == null)
        {
            UiNotifier.Info(Loc.T("MsgSelectBackup", "Select a backup first."));
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _restore.VerifyAsync(SelectedBackup.FullPath, GetRestoreDirectory());
            var state = _state.Read();
            state.LastRestoreVerificationAt = DateTime.Now;
            state.LastRestoreVerificationResult = result.Success
                ? Loc.F("MsgMaintenanceVerifyOkShort", "OK · {0:N0} records", result.TestRecordCount)
                : Loc.T(result.ErrorKey ?? string.Empty, result.Error ?? "failed");
            await _state.SaveAsync(state);

            UiNotifier.ShowDialog(
                null,
                result.Success
                    ? Loc.F("MsgRestoreVerifyOk",
                        "Restore verified: {0}\n\nTest records: {1}\nModels: {2}\nCalibrations: {3}\nAudit entries: {4}\nUsers: {5}\n\nRestored copy:\n{6}\n\nThe production database was not modified.",
                        Path.GetFileName(SelectedBackup.FullPath), result.TestRecordCount, result.ModelCount,
                        result.CalibrationCount, result.AuditCount, result.UserCount, result.RestoredPath)
                    : Loc.F("MsgRestoreVerifyFail",
                        "Restore verification failed for {0}.\n\nReason: {1}\n\nProduction database was not modified.",
                        Path.GetFileName(SelectedBackup.FullPath),
                        Loc.T(result.ErrorKey ?? string.Empty, result.Error ?? "unknown error")),
                Loc.T("BtnVerifyRestore", "Verify Restore"),
                System.Windows.MessageBoxButton.OK,
                result.Success ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Error);

            if (_audit != null)
                await _audit.LogAsync(AuditActions.VerifyBackupRestore, SelectedBackup.Name,
                    detail: result.Success ? $"records={result.TestRecordCount}" : result.Error,
                    success: result.Success);

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── 完整性检查 ───────────────────────────────────────────────────────

    [RelayCommand]
    private async Task IntegrityCheckAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        IsBusy = true;
        try
        {
            var result = await _integrity.CheckAsync();
            var state = _state.Read();
            state.LastIntegrityCheckAt = DateTime.Now;
            state.LastIntegrityCheckResult = result.Success && result.IntegrityOk && result.ForeignKeyViolations == 0
                ? Loc.T("MsgIntegrityOkShort", "OK")
                : Loc.T("MsgIntegrityFailedShort", "Issues found");
            await _state.SaveAsync(state);

            UiNotifier.ShowDialog(
                null,
                result.Success
                    ? Loc.F("MsgIntegrityResult",
                        "Integrity check: {0}\nForeign key violations: {1}\n\nTest records: {2:N0}\nAudit entries: {3:N0}\nQuality alerts: {4:N0}\nDevice events: {5:N0}",
                        result.IntegrityCheck, result.ForeignKeyViolations, result.TestRecordCount,
                        result.AuditEntryCount, result.QualityAlertCount, result.DeviceEventCount)
                    : Loc.F("MsgIntegrityCheckFailed", "Integrity check failed: {0}", result.Error ?? "unknown error"),
                Loc.T("BtnIntegrityCheck", "Integrity check"),
                System.Windows.MessageBoxButton.OK,
                result.Success && result.IntegrityOk ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── 清理前预览与执行 ─────────────────────────────────────────────────

    [RelayCommand]
    private async Task PreviewCleanupAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var settings = await _repo.GetRuntimeSettingsAsync();
        var candidates = DatabaseBackupService.ListBackups(GetBackupDirectory())
            .Skip(Math.Max(1, settings.BackupRetention))
            .ToList();

        CleanupCandidates.Clear();
        long total = 0;
        foreach (var file in candidates)
        {
            total += file.Length;
            CleanupCandidates.Add(new BackupCleanupItem(
                file.Name, file.FullName, file.Length, FormatSize(file.Length), file.LastWriteTime));
        }

        HasCleanupPreview = candidates.Count > 0;
        CleanupPreviewText = candidates.Count == 0
            ? Loc.F("MsgCleanupNothing", "Nothing to clean: {0} backup(s) retained, which meets the retention setting.",
                DatabaseBackupService.ListBackups(GetBackupDirectory()).Count)
            : Loc.F("MsgCleanupPreview", "Will delete {0} old backup(s), releasing {1}.",
                candidates.Count, FormatSize(total));
    }

    [RelayCommand]
    private async Task ExecuteCleanupAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (CleanupCandidates.Count == 0)
        {
            UiNotifier.Info(Loc.T("MsgCleanupPreviewFirst", "Preview the cleanup first."));
            return;
        }

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.F("MsgCleanupConfirm", "Delete {0} old backup file(s)? This cannot be undone.", CleanupCandidates.Count),
            Loc.T("BtnExecuteCleanup", "Delete old backups"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var settings = await _repo.GetRuntimeSettingsAsync();
            var prune = DatabaseBackupService.PruneDetailed(GetBackupDirectory(), settings.BackupRetention);
            CleanupCandidates.Clear();
            HasCleanupPreview = false;
            CleanupPreviewText = string.Empty;
            await LoadAsync();

            if (prune.HasFailures)
                UiNotifier.Warning(Loc.F("MsgCleanupPartial", "Deleted {0}, but {1} file(s) could not be deleted.",
                    prune.Deleted, prune.Failed));
            else
                UiNotifier.Success(Loc.F("MsgCleanupDone", "Cleaned up {0} old backup(s).", prune.Deleted));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── 按月归档 ─────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task PreviewArchiveAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (SelectedArchiveMonth == null) return;

        var preview = await _archive.PreviewMonthAsync(SelectedArchiveMonth.MonthStart);
        _lastArchivePreview = preview;
        HasArchivePreview = preview.MonthIsComplete && preview.RecordCount > 0;
        ArchivePreviewText = !preview.MonthIsComplete
            ? Loc.T("MsgArchiveMonthNotComplete", "Only completed months can be archived.")
            : preview.RecordCount == 0
                ? Loc.F("MsgArchiveEmpty", "{0:yyyy-MM} has no records to archive.", preview.MonthStart)
                : Loc.F("MsgArchivePreview", "{0:yyyy-MM}: {1:N0} record(s), estimated {2}. {3}",
                    preview.MonthStart, preview.RecordCount, FormatSize(preview.EstimatedBytes),
                    ArchiveDeleteSource
                        ? Loc.T("MsgArchiveWillDelete", "Records will be removed from production after verification.")
                        : Loc.T("MsgArchiveKeepSource", "Records will be copied to the archive and kept in production."));
    }

    [RelayCommand]
    private async Task ExecuteArchiveAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (SelectedArchiveMonth == null) return;
        if (_engine.IsTesting)
        {
            UiNotifier.Warning(Loc.T("MsgBackupTesting", "Cannot back up while a test is running."));
            return;
        }

        if (_lastArchivePreview == null || _lastArchivePreview.MonthStart != SelectedArchiveMonth.MonthStart)
        {
            await PreviewArchiveAsync();
            if (_lastArchivePreview == null) return;
        }

        var preview = _lastArchivePreview!;
        if (preview.RecordCount <= 0)
        {
            UiNotifier.Info(ArchivePreviewText);
            return;
        }

        string warning = ArchiveDeleteSource
            ? Loc.F("MsgArchiveConfirmDelete",
                "Archive {0:yyyy-MM} ({1:N0} records)? A full database backup will be created first, then records will be removed from production. Continue?",
                preview.MonthStart, preview.RecordCount)
            : Loc.F("MsgArchiveConfirmCopy",
                "Archive {0:yyyy-MM} ({1:N0} records)? A full database backup will be created first; production records will be kept.",
                preview.MonthStart, preview.RecordCount);

        if (UiNotifier.ShowDialog(null, warning, Loc.T("BtnArchiveMonth", "Archive month"),
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var result = await _archive.ArchiveMonthAsync(
                SelectedArchiveMonth.MonthStart, GetBackupDirectory(), ArchiveDeleteSource);
            if (!result.Success)
            {
                UiNotifier.Error(Loc.F("MsgArchiveFailed", "Archive failed: {0}", result.Error ?? "unknown error"));
                return;
            }

            var state = _state.Read();
            state.LastArchiveAt = DateTime.Now;
            state.LastArchiveResult = Loc.F("MsgArchiveStateOk", "{0:yyyy-MM} · {1:N0} records", preview.MonthStart, result.ArchivedRecords);
            await _state.SaveAsync(state);

            if (_audit != null)
                await _audit.LogAsync("DatabaseArchive", Path.GetFileName(result.ArchivePath ?? string.Empty),
                    detail: $"month={preview.MonthStart:yyyy-MM}, archived={result.ArchivedRecords}, deleted={result.DeletedRecords}");

            await PreviewArchiveAsync();
            await LoadAsync();
            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgArchiveDone",
                    "Archive created: {0}\n\nRecords in archive: {1:N0}\nRemoved from production: {2:N0}\nSafety backup: {3}",
                    Path.GetFileName(result.ArchivePath ?? string.Empty), result.ArchivedRecords,
                    result.DeletedRecords, Path.GetFileName(result.SafetyBackupPath ?? string.Empty)),
                Loc.T("BtnArchiveMonth", "Archive month"),
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── 按时间范围从归档恢复 ─────────────────────────────────────────────

    [RelayCommand]
    private async Task PreviewRestoreRangeAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (SelectedArchive == null)
        {
            UiNotifier.Info(Loc.T("MsgSelectArchive", "Select an archive first."));
            return;
        }

        DateTime toExclusive = RestoreToDate.Date.AddDays(1);
        var preview = await _archive.PreviewRestoreAsync(SelectedArchive.FilePath, RestoreFromDate.Date, toExclusive);
        _lastRestorePreview = preview;
        HasRestorePreview = preview.RecordCount > 0;
        RestorePreviewText = Loc.F("MsgRestoreRangePreview",
            "Will restore {0:N0} record(s) from {1:yyyy-MM-dd} to {2:yyyy-MM-dd}. Existing RecIds will not be duplicated.",
            preview.RecordCount, RestoreFromDate, RestoreToDate);
    }

    [RelayCommand]
    private async Task ExecuteRestoreRangeAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (SelectedArchive == null) return;
        if (_lastRestorePreview == null)
        {
            await PreviewRestoreRangeAsync();
            if (_lastRestorePreview == null) return;
        }

        if (UiNotifier.ShowDialog(
                null,
                Loc.F("MsgRestoreRangeConfirm",
                    "Insert archived records from {0:yyyy-MM-dd} to {1:yyyy-MM-dd} back into production? Existing records with the same RecId will be skipped.",
                    RestoreFromDate, RestoreToDate),
                Loc.T("BtnRestoreRange", "Restore range"),
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var result = await _archive.RestoreRangeAsync(
                SelectedArchive.FilePath, RestoreFromDate.Date, RestoreToDate.Date.AddDays(1));
            if (!result.Success)
            {
                UiNotifier.Error(Loc.F("MsgRestoreRangeFailed", "Restore failed: {0}", result.Error ?? "unknown error"));
                return;
            }

            await LoadAsync();
            UiNotifier.Success(Loc.F("MsgRestoreRangeDone",
                "Restored {0:N0} record(s); {1:N0} already existed and were skipped.", result.Inserted, result.Skipped));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ── 自动备份设置 ─────────────────────────────────────────────────────

    [RelayCommand]
    private async Task SaveAutoBackupSettingsAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var settings = await _repo.GetRuntimeSettingsAsync();
        var before = new
        {
            settings.AutoBackup,
            settings.BackupRetention,
            settings.BackupIntervalHours,
            settings.BackupDirectory
        };

        settings.AutoBackup = AutoBackup;
        settings.BackupRetention = Math.Clamp(BackupRetention, 1, 365);
        settings.BackupIntervalHours = Math.Clamp(BackupIntervalHours, 1, 168);
        settings.BackupDirectory = (BackupDirectory ?? string.Empty).Trim();
        BackupRetention = settings.BackupRetention;
        BackupIntervalHours = settings.BackupIntervalHours;
        BackupDirectory = settings.BackupDirectory;

        var after = new
        {
            settings.AutoBackup,
            settings.BackupRetention,
            settings.BackupIntervalHours,
            settings.BackupDirectory
        };
        var audit = _audit?.Create(AuditActions.SaveMaintenanceSettings, "runtime_settings", before, after);
        await _repo.SaveRuntimeSettingsWithAuditAsync(settings, audit);
        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);

        await LoadAsync();
        UiNotifier.Success(Loc.T("MsgMaintenanceSettingsSaved", "Maintenance settings saved."));
    }

    [RelayCommand]
    private void OpenArchiveFolder()
    {
        Directory.CreateDirectory(_archive.ArchiveRoot);
        Process.Start(new ProcessStartInfo("explorer.exe", _archive.ArchiveRoot) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        string directory = GetBackupDirectory();
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
    }

    private void BuildArchiveMonths()
    {
        ArchiveMonths.Clear();
        var currentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        for (int i = 1; i <= 24; i++)
        {
            var month = currentMonth.AddMonths(-i);
            ArchiveMonths.Add(new MaintenanceMonthOption(month, month.ToString("yyyy-MM")));
        }
        SelectedArchiveMonth ??= ArchiveMonths.FirstOrDefault();
    }

    private string GetBackupDirectory()
        => DatabaseBackupService.ResolveDirectory(BackupDirectory, App.ExportDirectory);

    private static string GetRestoreDirectory()
        => Path.Combine(App.ExportDirectory, "RestoreDrill");

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.00} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B"
    };
}