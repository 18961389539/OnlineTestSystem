using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Wpf.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// DeviceOpsViewModel 的备份与恢复部分（partial 拆分）。
/// </summary>
public partial class DeviceOpsViewModel
{
    private async Task RefreshBackupsAsync()
    {
        var info = await _backup.GetInfoAsync();
        DatabasePath = info.Path;
        DatabaseSizeText = info.SizeText;

        var backups = DatabaseBackupService.ListBackups(GetBackupDirectory());
        Backups.Clear();
        foreach (var file in backups.Take(10))
            Backups.Add(new BackupFileItem(
                file.Name, file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"), FormatSize(file.Length), file.FullName));

        BackupCountText = backups.Count.ToString();
        LastBackupText = backups.Count > 0 ? backups[0].LastWriteTime.ToString("yyyy-MM-dd HH:mm") : "—";
        BackupWarningText = BuildBackupWarning(info.Path, GetBackupDirectory());
        BackupFreeSpaceText = BuildFreeSpaceText(GetBackupDirectory());
    }

    private static string BuildFreeSpaceText(string backupDirectory)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(backupDirectory)) ?? string.Empty;
            if (root.Length == 0) return string.Empty;
            var drive = new DriveInfo(root);
            return drive.IsReady
                ? Loc.F("MsgBackupFreeSpace", "Free space: {0:0.0} GB", drive.AvailableFreeSpace / 1024.0 / 1024 / 1024)
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string BuildBackupWarning(string databasePath, string backupDirectory)
    {
        try
        {
            string dbRoot = Path.GetPathRoot(Path.GetFullPath(databasePath)) ?? string.Empty;
            string backupRoot = Path.GetPathRoot(Path.GetFullPath(backupDirectory)) ?? string.Empty;
            if (dbRoot.Length > 0 && string.Equals(dbRoot, backupRoot, StringComparison.OrdinalIgnoreCase))
                return Loc.T("MsgBackupSameDiskWarning",
                    "Backup and database are on the same disk; use a separate disk or network path.");
        }
        catch
        {
            // 路径解析失败时不做提示，备份本身会给出可读错误。
        }

        return string.Empty;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B"
    };

    private string GetBackupDirectory()
        => DatabaseBackupService.ResolveDirectory(BackupDirectory, App.ExportDirectory);

    private static string GetRestoreDirectory()
        => Path.Combine(
            string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
            "RestoreDrill");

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
            // 保留份数必须使用已保存的设置，不能用界面未保存的编辑值做不可逆清理。
            var settings = await _repo.GetRuntimeSettingsAsync();
            BackupRetention = settings.BackupRetention;
            string path = await _backup.BackupAsync(GetBackupDirectory());
            var prune = DatabaseBackupService.PruneDetailed(GetBackupDirectory(), settings.BackupRetention);
            int pruned = prune.Deleted;
            await RefreshBackupsAsync();

            UiNotifier.Success(pruned > 0
                ? Loc.F("MsgBackupDonePruned", "Backup created: {0} ({1} old backup(s) removed)",
                    Path.GetFileName(path), pruned)
                : Loc.F("MsgBackupDone", "Backup created: {0}", Path.GetFileName(path)));

            // 旧备份删不掉（被占用/无权限）说明「保留份数」没生效，磁盘会慢慢被填满，必须让操作员知道。
            if (prune.HasFailures)
            {
                Log.Warning("Backup retention could not delete {Count} old backup(s)", prune.Failed);
                UiNotifier.Warning(Loc.F("MsgBackupPruneSkipped",
                    "Backup created, but {0} old backup(s) could not be deleted (locked or read-only). Retention is not applied to them.",
                    prune.Failed));
            }

            // 备份文件已生成，但审计锚定侧车没写成功：库能恢复，只是完整性校验退化为「库内链尾」。
            // 必须让操作员看到，否则会误以为这份备份的锚定是完整的。
            if (_backup.LastBackupWarning != null)
            {
                Log.Warning("Backup created without audit anchor: {Warning}", _backup.LastBackupWarning);
                UiNotifier.Warning(_backup.LastBackupWarningKey is { } warningKey
                    ? Loc.F(warningKey, _backup.LastBackupWarning, _backup.LastBackupWarningDetail ?? string.Empty)
                    : Loc.T("MsgBackupAnchorMissing",
                        "Backup created, but the audit anchor sidecar is missing. Integrity check for this backup will rely on the audit chain inside the database only."));
            }

            if (_audit != null)
                await _audit.LogAsync(AuditActions.DatabaseBackup, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgBackupFailed", "Backup failed: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task VerifyRestoreAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_restore == null)
        {
            UiNotifier.Warning(Loc.T("MsgRestoreUnavailable", "Restore verification is not available."));
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("BtnVerifyRestore", "Verify Restore"),
            Filter = "SQLite backup (*.db)|*.db|All files (*.*)|*.*",
            InitialDirectory = GetBackupDirectory(),
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;

        await VerifyBackupAsync(dialog.FileName);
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

        await VerifyBackupAsync(SelectedBackup.FullPath);
    }

    [RelayCommand]
    private async Task RestoreSelectedBackupAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_restore == null || SelectedBackup == null)
        {
            UiNotifier.Info(Loc.T("MsgSelectBackup", "Select a backup first."));
            return;
        }
        if (_engine.IsTesting)
        {
            UiNotifier.Warning(Loc.T("OpsTestingHint", "A test is running; reconnect is disabled."));
            return;
        }

        var first = UiNotifier.ShowDialog(
            null,
            Loc.F("MsgRestoreSelectedConfirm",
                "Restore backup {0} to the production database? The current database will be backed up first, and the application will close.",
                SelectedBackup.Name),
            Loc.T("BtnRestoreSelectedBackup", "Restore selected backup"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (first != System.Windows.MessageBoxResult.Yes) return;

        var second = UiNotifier.ShowDialog(
            null,
            Loc.T("MsgRestoreSelectedSecondConfirm",
                "Second confirmation: the production database will be replaced. Continue?"),
            Loc.T("BtnRestoreSelectedBackup", "Restore selected backup"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (second != System.Windows.MessageBoxResult.Yes) return;

        bool lifecyclePaused = false;
        IsBusy = true;
        PausePolling();
        try
        {
            if (_lifetime != null)
            {
                await _lifetime.PrepareForDatabaseRestoreAsync();
                lifecyclePaused = true;
            }

            var production = await _backup.GetInfoAsync();
            var result = await _restore.RestoreToProductionAsync(
                SelectedBackup.FullPath,
                production.Path,
                GetRestoreDirectory(),
                Path.Combine(App.ExportDirectory, "PreRestore"));

            if (!result.Success)
            {
                if (_lifetime != null)
                {
                    await _lifetime.ResumeAsync();
                    lifecyclePaused = false;
                    StartPolling();
                }
                UiNotifier.Error(Loc.F("MsgRestoreSelectedFailed", "Restore failed: {0}",
                    Loc.T(result.ErrorKey ?? string.Empty, result.Error ?? "unknown error")));
                return;
            }

            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgRestoreSelectedOk",
                    "Database restored. The application will close and must be restarted.\n\nPre-restore backup:\n{0}",
                    result.PreRestorePath)
                + (string.IsNullOrWhiteSpace(result.Warning)
                    ? string.Empty
                    : "\n\n" + Loc.T("MsgRestoreAnchorWarning", "Audit-anchor warning: ")
                    + Loc.T(result.WarningKey ?? string.Empty, result.Warning)),
                Loc.T("BtnRestoreSelectedBackup", "Restore selected backup"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);

            System.Windows.Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            if (_lifetime != null && lifecyclePaused)
            {
                try
                {
                    await _lifetime.ResumeAsync();
                    StartPolling();
                }
                catch (Exception resumeEx)
                {
                    Log.Error(resumeEx, "Failed to resume application after database restore failure");
                }
            }
            UiNotifier.Error(Loc.F("MsgRestoreSelectedFailed", "Restore failed: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task VerifyBackupAsync(string filePath)
    {
        if (_restore == null) return;

        IsBusy = true;
        try
        {
            await VerifyBackupCoreAsync(filePath);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task VerifyBackupCoreAsync(string filePath)
    {
        if (_restore == null) return;

        var result = await _restore.VerifyAsync(filePath, GetRestoreDirectory());
        string fileName = Path.GetFileName(filePath);

        if (result.Success)
        {
            LastRestoreText = Loc.F("MsgRestoreVerifiedAt", "Verified {0:HH:mm}", DateTime.Now);
            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgRestoreVerifyOk",
                    "Restore verified: {0}\n\nTest records: {1}\nModels: {2}\nCalibrations: {3}\nAudit entries: {4}\nUsers: {5}\n\nRestored copy:\n{6}\n\nThe production database was not modified.",
                    fileName, result.TestRecordCount, result.ModelCount, result.CalibrationCount,
                    result.AuditCount, result.UserCount, result.RestoredPath),
                Loc.T("BtnVerifyRestore", "Verify Restore"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
        else
        {
            LastRestoreText = Loc.T("MsgRestoreFailedShort", "Verification failed");
            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgRestoreVerifyFail",
                    "Restore verification failed for {0}.\n\nReason: {1}\n\nProduction database was not modified.",
                    fileName, Loc.T(result.ErrorKey ?? string.Empty, result.Error ?? "unknown error")),
                Loc.T("BtnVerifyRestore", "Verify Restore"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
        }

        if (_audit != null)
        {
            await _audit.LogAsync(AuditActions.VerifyBackupRestore, fileName,
                detail: result.Success
                    ? $"records={result.TestRecordCount}, models={result.ModelCount}, audits={result.AuditCount}, restore={result.RestoredPath}"
                    : result.Error,
                success: result.Success);
        }
    }

    [RelayCommand]
    private void BrowseBackupDirectory()
    {
        string current = GetBackupDirectory();
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc.T("LblBackupDirectory", "Backup directory"),
            InitialDirectory = Directory.Exists(current) ? current : App.ExportDirectory
        };
        if (dialog.ShowDialog() == true) BackupDirectory = dialog.FolderName;
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        string dir = GetBackupDirectory();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }
}
