using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 现场诊断包：把系统信息、当前配置、设备事件与最近日志打成一个 zip，
/// 让现场只发一个文件就能复现问题，不必远程连机器翻目录。
/// </summary>
public sealed class DiagnosticsExporter
{
    /// <summary>单个日志文件最多打包 20MB 尾部，避免诊断包被大日志撑到数百 MB。</summary>
    private const long MaxLogBytesPerFile = 20 * 1024 * 1024;

    private readonly OnlineTestRepository _repo;
    private readonly ConfigPackageService _config;
    private readonly DatabaseBackupService _database;

    public DiagnosticsExporter(
        OnlineTestRepository repo,
        ConfigPackageService config,
        DatabaseBackupService database)
    {
        _repo = repo;
        _config = config;
        _database = database;
    }

    /// <summary>诊断包内事件 CSV 的表头；由界面按当前语言传入，默认英文便于技术支持读取。</summary>
    public sealed record DiagnosticsCsvLabels(
        string Timestamp,
        string Device,
        string Kind,
        string Message);

    public async Task<string> ExportAsync(
        string outputDirectory,
        string logDirectory,
        string appVersion,
        DiagnosticsCsvLabels? csvLabels = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDirectory);
        string zipPath = Path.Combine(outputDirectory, $"Diagnostics_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

        string tempDir = Path.Combine(Path.GetTempPath(), $"ots_diag_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string configPath = Path.Combine(tempDir, "config.otspkg");
            await _config.ExportAsync(configPath, appVersion, "diagnostics export", ct);

            var events = await _repo.QueryDeviceEventsAsync(500, ct);
            string eventsPath = Path.Combine(tempDir, "device-events.csv");
            await File.WriteAllTextAsync(eventsPath, BuildEventsCsv(events, csvLabels), new UTF8Encoding(true), ct);

            var database = await _database.GetInfoAsync(ct);
            var settings = await _repo.GetRuntimeSettingsAsync(ct);
            string infoPath = Path.Combine(tempDir, "system-info.txt");
            await File.WriteAllTextAsync(infoPath, BuildSystemInfo(database, settings, appVersion), new UTF8Encoding(false), ct);

            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            zip.CreateEntryFromFile(infoPath, "system-info.txt");
            zip.CreateEntryFromFile(configPath, "config.otspkg");
            zip.CreateEntryFromFile(eventsPath, "device-events.csv");

            string appSettings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (File.Exists(appSettings))
            {
                string sanitizedPath = Path.Combine(tempDir, "appsettings.sanitized.json");
                await File.WriteAllTextAsync(
                    sanitizedPath, await BuildSanitizedAppSettingsAsync(appSettings, ct), new UTF8Encoding(false), ct);
                zip.CreateEntryFromFile(sanitizedPath, "appsettings.sanitized.json");
            }

            // 只带最近两个日志文件，且每个只取尾部 20MB：够定位当前问题，又不至于把 zip 撑到几百 MB
            foreach (var log in LogTailReader.ListLogFiles(logDirectory).Take(2))
            {
                string entryName = "logs/" + Path.GetFileName(log);
                using var source = new FileStream(
                    log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long start = Math.Max(0, source.Length - MaxLogBytesPerFile);
                source.Seek(start, SeekOrigin.Begin);

                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                using var destination = entry.Open();
                // 同步 CopyTo 会忽略取消令牌：日志 20MB 时用户点「取消」要等它拷完，
                // 而且期间界面线程拿不到反馈。
                await source.CopyToAsync(destination, 81920, ct);
            }
        }
        catch
        {
            // 半成品 zip 比没有更糟：现场会以为包已生成，发给支持却打不开。
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
            throw;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        return zipPath;
    }

    /// <summary>只保留排查需要的路径配置，移除 Security 等可能暴露部署策略的节点。</summary>
    private static async Task<string> BuildSanitizedAppSettingsAsync(string path, CancellationToken ct)
    {
        string json = await File.ReadAllTextAsync(path, ct);
        var source = JsonNode.Parse(json);
        var result = new JsonObject();
        if (source != null)
        {
            foreach (string section in new[] { "Storage", "Release", "Monitor" })
            {
                if (source[section] is { } node)
                    result[section] = node.DeepClone();
            }
        }

        return result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string BuildEventsCsv(IReadOnlyList<DeviceEvent> events, DiagnosticsCsvLabels? labels)
    {
        labels ??= new DiagnosticsCsvLabels("Timestamp", "Device", "Kind", "Message");
        var sb = new StringBuilder();
        sb.Append(string.Join(',', new[]
        {
            Csv.Escape(labels.Timestamp), Csv.Escape(labels.Device), Csv.Escape(labels.Kind), Csv.Escape(labels.Message)
        })).AppendLine();
        foreach (var e in events)
        {
            sb.Append(e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")).Append(',')
              .Append(Csv.Escape(e.Device)).Append(',')
              .Append(Csv.Escape(e.Kind)).Append(',')
              .Append(Csv.Escape(e.Message)).AppendLine();
        }
        return sb.ToString();
    }

    private static string BuildSystemInfo(DatabaseFileInfo database, AppRuntimeSettings settings, string appVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Online Test System - diagnostics");
        sb.AppendLine("Generated : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("App       : v" + appVersion);
        sb.AppendLine("Machine   : " + Environment.MachineName);
        sb.AppendLine("OS        : " + RuntimeInformation.OSDescription);
        sb.AppendLine("Arch      : " + RuntimeInformation.OSArchitecture);
        sb.AppendLine("Runtime   : .NET " + Environment.Version);
        sb.AppendLine("TimeZone  : " + TimeZoneInfo.Local.DisplayName);
        sb.AppendLine();
        sb.AppendLine("Database  : " + database.Path);
        sb.AppendLine("DB size   : " + database.SizeText);
        sb.AppendLine("DB mtime  : " + (database.LastWriteTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "—"));
        sb.AppendLine();
        sb.AppendLine("Active model : " + settings.ActiveModelName);
        sb.AppendLine("Ports        : 4I4D=" + settings.Com4I4D + "  218A=" + settings.Com218A
                      + "  ZWD415=" + settings.ComZWD415 + "  BDSWL=" + settings.ComDwsp
                      + "  PSU=" + settings.ComPowerSupply + (settings.EnablePowerSupply ? " (" + settings.PowerSupplyProtocol + ")" : " (disabled)")
                      + "  HEC-1110=" + settings.ComAcPowerSource + (settings.EnableAcPowerSource ? "" : " (disabled)"));
        sb.AppendLine("IO map       : " + (string.IsNullOrWhiteSpace(settings.IoChannelMapJson) ? "default" : settings.IoChannelMapJson));
        sb.AppendLine("Mock         : " + settings.UseMockHardware);
        sb.AppendLine("AutoReconnect: " + settings.AutoReconnect);
        sb.AppendLine("AutoBackup   : " + settings.AutoBackup + " (keep " + settings.BackupRetention + ")");
        return sb.ToString();
    }
}
