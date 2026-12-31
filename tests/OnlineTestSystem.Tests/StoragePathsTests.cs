using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

public sealed class StoragePathsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"ots_storage_{Guid.NewGuid():N}");

    public StoragePathsTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Resolve_ExplicitRoot_PutsEveryRuntimePathUnderOneRoot()
    {
        string baseDir = Path.Combine(_tempDir, "app");
        string root = Path.Combine(_tempDir, "data-root");

        var paths = StoragePaths.Resolve(root, baseDir);

        Assert.Equal(Path.GetFullPath(root), paths.Root);
        Assert.Equal(Path.Combine(paths.Root, "Database", "OnlineTest.db"), paths.DatabasePath);
        Assert.Equal(Path.Combine(paths.Root, "Logs"), paths.LogDirectory);
        Assert.Equal(Path.Combine(paths.Root, "Exports"), paths.ExportDirectory);
        Assert.Equal(Path.Combine(paths.Root, "Backups"), paths.BackupDirectory);
        Assert.Equal(Path.Combine(paths.Root, "Archives"), paths.ArchiveDirectory);
        Assert.Equal(Path.Combine(paths.Root, "Journal"), paths.JournalDirectory);
        Assert.Equal(Path.Combine(paths.Root, "Spool"), paths.RawDataSpoolDirectory);
        Assert.Equal(Path.Combine(paths.Root, "Pending"), paths.PendingRecordsDirectory);
        Assert.Equal(Path.Combine(paths.Root, "TestRuns"), paths.TestRunArchiveDirectory);
        Assert.Equal(Path.Combine(paths.Root, "State", "MaintenanceState.json"), paths.MaintenanceStatePath);
        Assert.Equal(Path.Combine(paths.Root, "State", "AuditAnchors", "audit-anchor.json"), paths.AuditAnchorPath);

        string prefix = paths.Root + Path.DirectorySeparatorChar;
        Assert.All(paths.RuntimeDirectories, dir => Assert.StartsWith(prefix, dir, StringComparison.OrdinalIgnoreCase));
        Assert.All(
            new[]
            {
                paths.DatabasePath, paths.LogDirectory, paths.ExportDirectory, paths.BackupDirectory,
                paths.ArchiveDirectory, paths.JournalDirectory, paths.RawDataSpoolDirectory,
                paths.PendingRecordsDirectory, paths.TestRunArchiveDirectory, paths.MaintenanceStatePath,
                paths.AuditAnchorPath, paths.InstanceLockPath
            },
            path => Assert.StartsWith(prefix, path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Resolve_EmptyConfig_UsesMachineDefaultRootNotProgramDirectoryOrUserProfile()
    {
        string baseDir = Path.Combine(_tempDir, "app");
        string machineRoot = Path.Combine(_tempDir, "machine-root");

        var paths = StoragePaths.Resolve(null, baseDir, machineRoot);

        Assert.Equal(Path.GetFullPath(machineRoot), paths.Root);
    }

    [Fact]
    public void Resolve_RelativeConfig_IsRelativeToProgramDirectory()
    {
        string baseDir = Path.Combine(_tempDir, "app");

        var paths = StoragePaths.Resolve("RuntimeData", baseDir, Path.Combine(_tempDir, "unused"));

        Assert.Equal(Path.GetFullPath(Path.Combine(baseDir, "RuntimeData")), paths.Root);
    }

    [Fact]
    public void Resolve_ExpandsEnvironmentVariables()
    {
        string? temp = Environment.GetEnvironmentVariable("TEMP");
        Assert.False(string.IsNullOrWhiteSpace(temp));

        var paths = StoragePaths.Resolve("%TEMP%\\OtsStorageTest", Path.Combine(_tempDir, "app"));

        Assert.Equal(Path.GetFullPath(Path.Combine(temp!, "OtsStorageTest")), paths.Root);
    }

    [Fact]
    public void EnsureWritable_CreatesRuntimeDirectoriesAndLeavesNoProbeFiles()
    {
        string root = Path.Combine(_tempDir, "writable-root");
        var paths = new StoragePaths(root);

        paths.EnsureWritable();

        Assert.True(Directory.Exists(paths.Root));
        Assert.All(paths.RuntimeDirectories, dir => Assert.True(Directory.Exists(dir), dir));
        Assert.Empty(Directory.EnumerateFiles(paths.Root, ".write_probe_*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void SingleInstanceLock_ExcludesSecondHolderAndReleasesOnDispose()
    {
        string lockPath = Path.Combine(_tempDir, "root", StoragePaths.InstanceLockFileName);

        var first = SingleInstanceLock.TryAcquire(lockPath, TimeSpan.Zero);
        Assert.NotNull(first);

        Assert.Null(SingleInstanceLock.TryAcquire(lockPath, TimeSpan.FromMilliseconds(50)));

        first!.Dispose();
        using var second = SingleInstanceLock.TryAcquire(lockPath, TimeSpan.FromSeconds(1));
        Assert.NotNull(second);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // 临时目录删不掉不影响测试结论。
        }
    }
}
