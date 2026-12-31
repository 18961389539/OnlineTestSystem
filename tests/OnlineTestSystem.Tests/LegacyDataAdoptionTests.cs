using System.Text.Json;
using Microsoft.Data.Sqlite;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Services;

namespace OnlineTestSystem.Tests;

public sealed class LegacyDataAdoptionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_adopt_{Guid.NewGuid():N}");

    public LegacyDataAdoptionTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Adopt_PortableLayout_CopiesDatabaseAndAllRuntimeDataWithoutDeletingSource()
    {
        string baseDir = Path.Combine(_tempDir, "app");
        string localApp = Path.Combine(_tempDir, "localapp");
        string legacyRoot = baseDir;
        string userState = Path.Combine(localApp, StoragePaths.DefaultDirectoryName);
        string legacyDb = Path.Combine(baseDir, "Data", StoragePaths.DatabaseFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyDb)!);
        Directory.CreateDirectory(userState);

        // 让旧库停留在 WAL 模式且保持一个连接不关闭，验证迁移取到的是包含 WAL 的一致性快照。
        using var legacyConnection = CreateWalDatabase(legacyDb, "portable-value");
        string oldArchivePath = Path.Combine(baseDir, "Exports", "Archive", "OnlineTest_Archive_202611.db");
        WriteText(Path.Combine(baseDir, "Logs", "app-20261231.log"), "log");
        WriteText(Path.Combine(baseDir, "Exports", "Backup", "OnlineTest_20261231_120000_000.db"), "backup");
        WriteText(Path.Combine(baseDir, "Exports", "Backup", "OnlineTest_20261231_120000_000.db.audit-anchor.json"), "{}");
        WriteText(oldArchivePath, "archive");
        WriteText(Path.Combine(baseDir, "Exports", "AuditAnchors", "audit-anchor.json"), "{\"lastId\":7}");
        WriteText(Path.Combine(baseDir, "Exports", "MaintenanceState.json"), "{\"lastArchiveAt\":\"2026-12-31T00:00:00\"}");
        WriteText(Path.Combine(baseDir, "Exports", "EventArchive", "events.csv"), "event");
        WriteText(Path.Combine(baseDir, "Exports", "ConfigBackup", "cfg.otspkg"), "pkg");
        WriteText(Path.Combine(baseDir, "Exports", "Archive", "archive-manifest.json"), JsonSerializer.Serialize(new[]
        {
            new Dictionary<string, object?>
            {
                ["Month"] = "2026-11",
                ["FilePath"] = oldArchivePath,
                ["RecordCount"] = 12,
                ["SizeBytes"] = 7
            }
        }));
        WriteText(Path.Combine(userState, "TestRunJournal", "rec1", "manifest.json"), "{}");
        WriteText(Path.Combine(userState, "TestRuns", "rec1.json.gz"), "raw");
        WriteText(Path.Combine(userState, "RawDataSpool", "jobs", "job.json"), "{}");
        WriteText(Path.Combine(userState, "PendingRecords", "rec1.json"), "{}");

        LegacyDataLocation? legacy = LegacyDataAdoption.Detect(baseDir, localApp);
        Assert.NotNull(legacy);
        Assert.Equal("portable", legacy!.Layout);
        Assert.Equal(Path.GetFullPath(legacyDb), Path.GetFullPath(legacy.DatabasePath));
        Assert.Equal(Path.GetFullPath(baseDir), legacy.LegacyRoot);
        Assert.Equal(Path.GetFullPath(userState), legacy.UserStateRoot);

        var target = new StoragePaths(Path.Combine(_tempDir, "new-root"));
        LegacyDataAdoptionResult result = LegacyDataAdoption.Adopt(target, legacy);

        Assert.True(result.Adopted);
        Assert.Empty(result.Warnings);
        Assert.True(result.CopiedFiles >= 14);
        Assert.Equal("portable-value", ReadSingleValue(target.DatabasePath));

        Assert.True(File.Exists(Path.Combine(target.LogDirectory, "app-20261231.log")));
        Assert.True(File.Exists(Path.Combine(target.BackupDirectory, "OnlineTest_20261231_120000_000.db")));
        Assert.True(File.Exists(Path.Combine(target.BackupDirectory, "OnlineTest_20261231_120000_000.db.audit-anchor.json")));
        Assert.True(File.Exists(Path.Combine(target.ArchiveDirectory, "OnlineTest_Archive_202611.db")));
        Assert.True(File.Exists(Path.Combine(target.AuditAnchorDirectory, "audit-anchor.json")));
        Assert.True(File.Exists(target.MaintenanceStatePath));
        Assert.True(File.Exists(Path.Combine(target.ExportDirectory, "EventArchive", "events.csv")));
        Assert.True(File.Exists(Path.Combine(target.ExportDirectory, "ConfigBackup", "cfg.otspkg")));
        Assert.False(Directory.Exists(Path.Combine(target.ExportDirectory, "Backup")));
        Assert.False(Directory.Exists(Path.Combine(target.ExportDirectory, "Archive")));
        Assert.True(File.Exists(Path.Combine(target.JournalDirectory, "rec1", "manifest.json")));
        Assert.True(File.Exists(Path.Combine(target.TestRunArchiveDirectory, "rec1.json.gz")));
        Assert.True(File.Exists(Path.Combine(target.RawDataSpoolDirectory, "jobs", "job.json")));
        Assert.True(File.Exists(Path.Combine(target.PendingRecordsDirectory, "rec1.json")));

        // 归档清单里的绝对路径必须改写到新的 Archives 目录。
        using (JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(target.ArchiveDirectory, "archive-manifest.json"))))
        {
            string? rewritten = manifest.RootElement[0].GetProperty("FilePath").GetString();
            Assert.Equal(Path.Combine(target.ArchiveDirectory, "OnlineTest_Archive_202611.db"), rewritten);
        }

        // 原数据保持不变。
        Assert.True(File.Exists(legacyDb));
        Assert.True(File.Exists(oldArchivePath));

        // 目标库已存在时再次调用是幂等的，不会再复制或覆盖。
        LegacyDataAdoptionResult second = LegacyDataAdoption.Adopt(target, legacy);
        Assert.False(second.Adopted);
        Assert.Equal("portable-value", ReadSingleValue(target.DatabasePath));

        legacyConnection.Dispose();
    }

    [Fact]
    public void Adopt_PerUserFallbackLayout_MapsLegacyFallbackDirectories()
    {
        string baseDir = Path.Combine(_tempDir, "empty-app");
        Directory.CreateDirectory(baseDir);
        string localApp = Path.Combine(_tempDir, "localapp");
        string fallbackRoot = Path.Combine(localApp, StoragePaths.DefaultDirectoryName);
        string legacyDb = Path.Combine(fallbackRoot, "Data", StoragePaths.DatabaseFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyDb)!);
        CreateSimpleDatabase(legacyDb, "fallback-value");
        WriteText(Path.Combine(fallbackRoot, "Logs", "app.log"), "log");
        WriteText(Path.Combine(fallbackRoot, "Exports", "Backup", "old.db"), "backup");
        WriteText(Path.Combine(fallbackRoot, "TestRuns", "run.json.gz"), "raw");

        LegacyDataLocation? legacy = LegacyDataAdoption.Detect(baseDir, localApp);
        Assert.NotNull(legacy);
        Assert.Equal("per-user", legacy!.Layout);
        Assert.Equal(Path.GetFullPath(fallbackRoot), legacy.LegacyRoot);

        var target = new StoragePaths(Path.Combine(_tempDir, "new-root"));
        LegacyDataAdoptionResult result = LegacyDataAdoption.Adopt(target, legacy);

        Assert.True(result.Adopted);
        Assert.Empty(result.Warnings);
        Assert.Equal("fallback-value", ReadSingleValue(target.DatabasePath));
        Assert.True(File.Exists(Path.Combine(target.LogDirectory, "app.log")));
        Assert.True(File.Exists(Path.Combine(target.BackupDirectory, "old.db")));
        Assert.True(File.Exists(Path.Combine(target.TestRunArchiveDirectory, "run.json.gz")));
    }

    [Fact]
    public void Adopt_NeverOverwritesExistingTargetDatabase()
    {
        string baseDir = Path.Combine(_tempDir, "app");
        string localApp = Path.Combine(_tempDir, "localapp");
        string legacyDb = Path.Combine(baseDir, "Data", StoragePaths.DatabaseFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyDb)!);
        CreateSimpleDatabase(legacyDb, "legacy-value");

        var target = new StoragePaths(Path.Combine(_tempDir, "new-root"));
        target.EnsureDirectories();
        CreateSimpleDatabase(target.DatabasePath, "current-value");

        LegacyDataLocation? legacy = LegacyDataAdoption.Detect(baseDir, localApp);
        Assert.NotNull(legacy);

        LegacyDataAdoptionResult result = LegacyDataAdoption.Adopt(target, legacy!);

        Assert.False(result.Adopted);
        Assert.Equal("current-value", ReadSingleValue(target.DatabasePath));
    }

    [Fact]
    public void Detect_ReturnsNullWhenNoLegacyDatabaseExists()
    {
        Assert.Null(LegacyDataAdoption.Detect(Path.Combine(_tempDir, "no-app"), Path.Combine(_tempDir, "no-local")));
    }

    private static SqliteConnection CreateWalDatabase(string path, string value)
    {
        string connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        using (var setup = connection.CreateCommand())
        {
            setup.CommandText =
                "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;" +
                "CREATE TABLE legacy_item (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);";
            setup.ExecuteNonQuery();
        }
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO legacy_item (Value) VALUES ($value);";
            insert.Parameters.AddWithValue("$value", value);
            insert.ExecuteNonQuery();
        }
        return connection;
    }

    private static void CreateSimpleDatabase(string path, string value)
    {
        string connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE IF NOT EXISTS legacy_item (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);" +
            "DELETE FROM legacy_item;" +
            "INSERT INTO legacy_item (Value) VALUES ($value);";
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private static string? ReadSingleValue(string path)
    {
        string connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM legacy_item LIMIT 1;";
        return Convert.ToString(command.ExecuteScalar());
    }

    private static void WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录删不掉不影响测试结论。
        }
    }
}
