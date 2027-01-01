using System.IO;
using System.Text;
using System.Text.Json;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>质量统计页的目标基准（目标良率 / 目标 Cpk）。</summary>
public sealed record QualityTargets(double TargetYield, double TargetCpk);

/// <summary>
/// 质量目标基准持久化：目标良率与目标 Cpk 是操作员的判定口径，
/// 重启后必须保留，否则能力判级与结论卡会悄悄回到默认值。
/// 文件损坏或不可写时回退默认值，不阻断质量页使用。
/// </summary>
public sealed class QualityTargetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string? _path;

    public QualityTargetStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public string? Path => _path;

    public QualityTargets? Read()
    {
        if (_path == null) return null;
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return null;
                return JsonSerializer.Deserialize<QualityTargets>(File.ReadAllText(_path), JsonOptions);
            }
            catch
            {
                return null;
            }
        }
    }

    public void Write(QualityTargets targets)
    {
        if (_path == null) return;
        lock (_gate)
        {
            try
            {
                string? dir = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(targets, JsonOptions), new UTF8Encoding(false));
                File.Move(temp, _path, overwrite: true);
            }
            catch
            {
                // 目标口径写盘失败不能影响统计页交互；下次修改会再尝试。
            }
        }
    }
}
