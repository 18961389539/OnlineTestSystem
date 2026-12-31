using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 旧版本数据位置（升级前的布局）：数据库在程序目录 Data 或 LocalAppData 回退目录，
/// 日志/导出在程序目录（或回退目录），Journal/原始曲线/待补存固定落在 LocalAppData。
/// </summary>
public sealed record LegacyDataLocation(
    string Layout,
    string LegacyRoot,
    string UserStateRoot,
    string DatabasePath);

public sealed record LegacyDataAdoptionResult(
    bool Adopted,
    string SourceDatabasePath,
    int CopiedFiles,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 首次切换到统一 DataRoot 时，把旧布局数据“复制”到新根目录（绝不移动/删除旧数据）。
/// 目标库已存在时不做任何事，因此重复启动是幂等的。
/// </summary>
public static class LegacyDataAdoption
{
    private static readonly string[] ReservedExportEntries =
    {
        "Archive", "Backup", "AuditAnchors", "MaintenanceState.json"
    };

    /// <summary>探测旧版本数据；返回 null 表示没有可迁移的旧库。</summary>
    public static LegacyDataLocation? Detect(string baseDirectory, string localAppDataDirectory)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            string portableRoot = Path.GetFullPath(baseDirectory);
            string portableDb = Path.Combine(portableRoot, "Data", StoragePaths.DatabaseFileName);
            if (File.Exists(portableDb))
            {
                string userStateRoot = string.IsNullOrWhiteSpace(localAppDataDirectory)
                    ? portableRoot
                    : Path.Combine(localAppDataDirectory, StoragePaths.DefaultDirectoryName);
                return new LegacyDataLocation("portable", portableRoot, userStateRoot, portableDb);
            }
        }

        if (!string.IsNullOrWhiteSpace(localAppDataDirectory))
        {
            string fallbackRoot = Path.Combine(localAppDataDirectory, StoragePaths.DefaultDirectoryName);
            string fallbackDb = Path.Combine(fallbackRoot, "Data", StoragePaths.DatabaseFileName);
            if (File.Exists(fallbackDb))
                return new LegacyDataLocation("per-user", fallbackRoot, fallbackRoot, fallbackDb);
        }

        return null;
    }

    public static LegacyDataAdoptionResult Adopt(StoragePaths target, LegacyDataLocation legacy)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(legacy);

        // 目标库已存在：已有新数据，绝不再用旧库覆盖。
        if (File.Exists(target.DatabasePath))
            return new LegacyDataAdoptionResult(false, legacy.DatabasePath, 0, Array.Empty<string>());
        if (!File.Exists(legacy.DatabasePath))
            throw new FileNotFoundException("Legacy database was not found.", legacy.DatabasePath);

        target.EnsureDirectories();
        string tempDb = target.DatabasePath + ".adopting";
        CleanupDatabaseFiles(tempDb);

        // 目标数据库最后才落位：它存在即代表本次迁移已提交。若复制可选目录途中崩溃，
        // 下次启动仍会重新进入迁移并跳过已复制文件，而不会留下“有库但目录不完整”的状态。
        try
        {
            CopyDatabase(legacy.DatabasePath, tempDb);

            var warnings = new List<string>();
            int copied = 1; // 数据库本身

            void AddDirectory(string source, string destination, ISet<string>? excludedTopLevel = null)
                => copied += CopyDirectoryIfPresent(source, destination, excludedTopLevel, warnings);

            void AddFile(string source, string destination)
                => copied += CopyFileIfMissing(source, destination, warnings);

            AddDirectory(Path.Combine(legacy.LegacyRoot, "Logs"), target.LogDirectory);

            // Exports 下四类数据在新根目录中各自有固定位置，其余内容（事件归档、配置备份、
            // 恢复演练等）仍留在 Exports；Backup/AuditAnchors 等不要重复复制一份。
            string legacyExports = Path.Combine(legacy.LegacyRoot, "Exports");
            AddDirectory(Path.Combine(legacyExports, "Archive"), target.ArchiveDirectory);
            AddDirectory(Path.Combine(legacyExports, "Backup"), target.BackupDirectory);
            AddDirectory(Path.Combine(legacyExports, "AuditAnchors"), target.AuditAnchorDirectory);
            AddFile(Path.Combine(legacyExports, "MaintenanceState.json"), target.MaintenanceStatePath);
            AddDirectory(legacyExports, target.ExportDirectory, new HashSet<string>(ReservedExportEntries, StringComparer.OrdinalIgnoreCase));

            AddDirectory(Path.Combine(legacy.UserStateRoot, "TestRunJournal"), target.JournalDirectory);
            AddDirectory(Path.Combine(legacy.UserStateRoot, "TestRuns"), target.TestRunArchiveDirectory);
            AddDirectory(Path.Combine(legacy.UserStateRoot, "RawDataSpool"), target.RawDataSpoolDirectory);
            AddDirectory(Path.Combine(legacy.UserStateRoot, "PendingRecords"), target.PendingRecordsDirectory);
            AddDirectory(Path.Combine(legacy.UserStateRoot, "Archives"), target.ArchiveDirectory);
            AddFile(Path.Combine(legacy.UserStateRoot, "MaintenanceState.json"), target.MaintenanceStatePath);

            RewriteArchiveManifest(target.ArchiveDirectory, warnings);
            File.Move(tempDb, target.DatabasePath);
            return new LegacyDataAdoptionResult(true, legacy.DatabasePath, copied, warnings);
        }
        catch
        {
            CleanupDatabaseFiles(tempDb);
            throw;
        }
    }

    private static void CopyDatabase(string sourcePath, string destinationPath)
    {
        string sourceConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        string destinationConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        using var source = new SqliteConnection(sourceConnectionString);
        using var destination = new SqliteConnection(destinationConnectionString);
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);

        using var check = destination.CreateCommand();
        check.CommandText = "PRAGMA quick_check;";
        string? result = Convert.ToString(check.ExecuteScalar());
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Legacy database quick_check failed: {result ?? "(null)"}");
    }

    private static int CopyDirectoryIfPresent(
        string sourceDirectory,
        string targetDirectory,
        ISet<string>? excludedTopLevel,
        List<string> warnings)
    {
        if (!Directory.Exists(sourceDirectory)) return 0;

        string sourceFull = TrimSeparator(Path.GetFullPath(sourceDirectory));
        string targetFull = TrimSeparator(Path.GetFullPath(targetDirectory));
        if (string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase)) return 0;
        if (IsUnder(targetFull, sourceFull))
        {
            warnings.Add($"Skipped '{sourceDirectory}': target '{targetDirectory}' is inside the source directory.");
            return 0;
        }

        int copied = 0;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(sourceFull, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not enumerate '{sourceDirectory}': {ex.Message}");
            return 0;
        }

        foreach (string file in files)
        {
            string relative = Path.GetRelativePath(sourceFull, file);
            string topLevel = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (excludedTopLevel != null && excludedTopLevel.Contains(topLevel)) continue;

            string destination = Path.Combine(targetFull, relative);
            if (File.Exists(destination)) continue;
            try
            {
                string? directory = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.Copy(file, destination, overwrite: false);
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{relative}: {ex.Message}");
            }
        }
        return copied;
    }

    private static int CopyFileIfMissing(string sourcePath, string destinationPath, List<string> warnings)
    {
        if (!File.Exists(sourcePath) || File.Exists(destinationPath)) return 0;
        try
        {
            string? directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.Copy(sourcePath, destinationPath, overwrite: false);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"{Path.GetFileName(sourcePath)}: {ex.Message}");
            return 0;
        }
    }

    /// <summary>归档清单里记录的是旧绝对路径；复制后改写到新 Archives 目录，避免旧目录删除后归档“消失”。</summary>
    private static void RewriteArchiveManifest(string archiveDirectory, List<string> warnings)
    {
        string manifestPath = Path.Combine(archiveDirectory, "archive-manifest.json");
        if (!File.Exists(manifestPath)) return;

        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
            if (root is not JsonArray entries) return;

            bool changed = false;
            foreach (JsonNode? entry in entries)
            {
                if (entry is not JsonObject item) continue;
                if (item["FilePath"] is not JsonValue value || !value.TryGetValue<string>(out string? oldPath))
                    continue;
                if (string.IsNullOrWhiteSpace(oldPath)) continue;

                string mapped = Path.Combine(archiveDirectory, Path.GetFileName(oldPath));
                if (string.Equals(oldPath, mapped, StringComparison.OrdinalIgnoreCase)) continue;
                item["FilePath"] = mapped;
                changed = true;
            }
            if (!changed) return;

            string temp = manifestPath + ".rewrite.tmp";
            File.WriteAllText(temp, entries.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, manifestPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            warnings.Add($"archive-manifest.json: {ex.Message}");
        }
    }

    private static string TrimSeparator(string path)
        => Path.TrimEndingDirectorySeparator(path);

    private static bool IsUnder(string candidate, string parent)
    {
        if (string.Equals(candidate, parent, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = parent.EndsWith(Path.DirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanupDatabaseFiles(string path)
    {
        foreach (string candidate in new[] { path, path + "-journal", path + "-wal", path + "-shm" })
        {
            try { if (File.Exists(candidate)) File.Delete(candidate); } catch { }
        }
    }
}
