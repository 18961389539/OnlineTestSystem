using System.Text;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 单机运行数据目录的唯一入口：数据库、日志、导出、备份、归档、Journal、待补存、
/// 原始曲线与审计状态全部落在同一个 DataRoot 下，避免数据跟着程序目录或 Windows
/// 用户目录分叉。
/// </summary>
public sealed class StoragePaths
{
    public const string DefaultDirectoryName = "OnlineTestSystem";
    public const string DatabaseFileName = "OnlineTest.db";
    public const string InstanceLockFileName = ".instance.lock";

    public StoragePaths(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("Data root is required.", nameof(root));
        Root = Path.GetFullPath(root.Trim());
    }

    /// <summary>数据根目录（绝对路径）。</summary>
    public string Root { get; }

    public string DatabaseDirectory => Path.Combine(Root, "Database");
    public string DatabasePath => Path.Combine(DatabaseDirectory, DatabaseFileName);
    public string LogDirectory => Path.Combine(Root, "Logs");
    public string ExportDirectory => Path.Combine(Root, "Exports");
    public string BackupDirectory => Path.Combine(Root, "Backups");
    public string ArchiveDirectory => Path.Combine(Root, "Archives");
    public string JournalDirectory => Path.Combine(Root, "Journal");
    public string RawDataSpoolDirectory => Path.Combine(Root, "Spool");
    public string PendingRecordsDirectory => Path.Combine(Root, "Pending");
    public string TestRunArchiveDirectory => Path.Combine(Root, "TestRuns");
    public string StateDirectory => Path.Combine(Root, "State");
    public string AuditAnchorDirectory => Path.Combine(StateDirectory, "AuditAnchors");
    public string AuditAnchorPath => Path.Combine(AuditAnchorDirectory, "audit-anchor.json");
    public string MaintenanceStatePath => Path.Combine(StateDirectory, "MaintenanceState.json");
    public string InstanceLockPath => Path.Combine(Root, InstanceLockFileName);

    /// <summary>启动时必须存在且可写的运行目录（不含根目录本身）。</summary>
    public IReadOnlyList<string> RuntimeDirectories => new[]
    {
        DatabaseDirectory,
        LogDirectory,
        ExportDirectory,
        BackupDirectory,
        ArchiveDirectory,
        JournalDirectory,
        RawDataSpoolDirectory,
        PendingRecordsDirectory,
        TestRunArchiveDirectory,
        StateDirectory
    };

    /// <summary>
    /// 解析数据根目录：
    /// · 显式配置 Storage:DataRoot 时按配置（支持 %ENV% 环境变量；相对路径相对程序目录）；
    /// · 未配置时默认落到机器级 %ProgramData%\OnlineTestSystem，避免按 Windows 用户分叉。
    /// </summary>
    public static StoragePaths Resolve(
        string? configuredDataRoot,
        string baseDirectory,
        string? machineDefaultRoot = null)
    {
        string? configured = configuredDataRoot?.Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string expanded = Environment.ExpandEnvironmentVariables(configured);
            if (!Path.IsPathRooted(expanded))
            {
                string baseDir = string.IsNullOrWhiteSpace(baseDirectory)
                    ? AppContext.BaseDirectory
                    : baseDirectory;
                expanded = Path.Combine(baseDir, expanded);
            }
            return new StoragePaths(expanded);
        }

        if (!string.IsNullOrWhiteSpace(machineDefaultRoot))
            return new StoragePaths(machineDefaultRoot);

        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(common))
            common = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(common))
            common = AppContext.BaseDirectory;
        return new StoragePaths(Path.Combine(common, DefaultDirectoryName));
    }

    /// <summary>创建全部运行目录；不删除、不覆盖已有数据。</summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        foreach (string directory in RuntimeDirectories)
            Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// 创建目录并逐个做写探针；不可写时抛出带目录与配置提示的异常，
    /// 避免运行到写库时才以模糊的 SQLite 错误失败。
    /// </summary>
    public void EnsureWritable()
    {
        EnsureDirectories();
        foreach (string directory in new[] { Root }.Concat(RuntimeDirectories))
        {
            string probe = Path.Combine(directory, $".write_probe_{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(probe, "ok", Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"Data directory is not writable: '{directory}'. " +
                    "Set Storage:DataRoot in appsettings.json to a writable local folder and restart.", ex);
            }
            finally
            {
                try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            }
        }
    }
}
