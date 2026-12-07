using System.Globalization;
using System.Text;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Data.Services;

public sealed record DeviceEventArchiveResult(string Path, int Count);

/// <summary>
/// 设备事件归档：清空事件前先导出 CSV，保留断线/通信错误的追溯证据。
/// </summary>
public sealed class DeviceEventArchiveService
{
    private const int MaxArchiveEvents = 5000;

    private readonly OnlineTestRepository _repo;

    public DeviceEventArchiveService(OnlineTestRepository repo) => _repo = repo;

    public async Task<DeviceEventArchiveResult> ExportAsync(
        string directory,
        IReadOnlyList<DeviceEvent>? events = null,
        CancellationToken ct = default)
    {
        var list = events ?? await _repo.QueryDeviceEventsAsync(MaxArchiveEvents, ct);
        Directory.CreateDirectory(directory);

        string path = Path.Combine(directory, $"DeviceEvents_{DateTime.Now:yyyyMMdd_HHmmss_fff}.csv");
        var builder = new StringBuilder();
        builder.AppendLine("Timestamp,Device,Kind,Message");
        foreach (var item in list)
        {
            builder.Append(item.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
                .Append(Escape(item.Device)).Append(',')
                .Append(Escape(item.Kind)).Append(',')
                .Append(Escape(item.Message)).AppendLine();
        }

        await File.WriteAllTextAsync(path, builder.ToString(), new UTF8Encoding(true), ct);
        return new DeviceEventArchiveResult(path, list.Count);
    }

    private static string Escape(string? value)
    {
        string text = value ?? string.Empty;
        if (!text.Contains(',') && !text.Contains('"') && !text.Contains('\n') && !text.Contains('\r'))
            return text;
        return '"' + text.Replace("\"", "\"\"") + '"';
    }
}