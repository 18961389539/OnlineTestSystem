using System.Text;
using System.Text.Json;

namespace OnlineTestSystem.Data.Services;

/// <summary>维护中心需要跨重启保留的时间戳与结果摘要。</summary>
public sealed class MaintenanceState
{
    public DateTime? LastRestoreVerificationAt { get; set; }
    public string LastRestoreVerificationResult { get; set; } = string.Empty;
    public DateTime? LastIntegrityCheckAt { get; set; }
    public string LastIntegrityCheckResult { get; set; } = string.Empty;
    public DateTime? LastArchiveAt { get; set; }
    public string LastArchiveResult { get; set; } = string.Empty;
}

/// <summary>
/// 维护状态持久化：备份/恢复验证的时间不能只存在内存里，
/// 否则重启后「最近一次恢复验证时间」永远是空，现场无法证明演练做过。
/// </summary>
public sealed class MaintenanceStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;

    public MaintenanceStateStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "MaintenanceState.json")
            : path;
    }

    public string Path => _path;

    public MaintenanceState Read()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return new MaintenanceState();
                return JsonSerializer.Deserialize<MaintenanceState>(File.ReadAllText(_path), JsonOptions)
                       ?? new MaintenanceState();
            }
            catch
            {
                return new MaintenanceState();
            }
        }
    }

    public async Task SaveAsync(MaintenanceState state, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, _path, overwrite: true);
        }

        await Task.CompletedTask;
    }
}