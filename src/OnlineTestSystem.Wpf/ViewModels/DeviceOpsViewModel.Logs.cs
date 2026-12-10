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
/// DeviceOpsViewModel 的日志与诊断部分（partial 拆分）。
/// </summary>
public partial class DeviceOpsViewModel
{
    [RelayCommand]
    private async Task RefreshLogAsync()
    {
        _logLoadCts?.Cancel();
        _logLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _logLoadCts = cts;

        if (string.IsNullOrWhiteSpace(SelectedLogFile))
        {
            LogText = Loc.T("OpsLogEmpty", "No log files yet.");
            SelectedLogInfoText = string.Empty;
            ApplyLogFilter();
            return;
        }
        if (!_logPaths.TryGetValue(SelectedLogFile, out var path)) return;
        SelectedLogInfoText = BuildLogFileInfo(SelectedLogFile);

        try
        {
            var (text, error) = await Task.Run(() => LogTailReader.TryReadTail(path, 500), cts.Token);
            if (cts.IsCancellationRequested) return;

            if (error != null)
            {
                // 权限/占用与「日志本来就是空的」必须区分开，否则现场只看到一片空白
                LogText = Loc.F("MsgLogReadFailed", "Failed to read log: {0}", error);
                LogInfoText = string.Empty;
                ApplyLogFilter();
                return;
            }

            LogText = text;
            LogInfoText = Loc.T("OpsLogTailInfo", "Showing up to the last 512 KB / 500 lines.");
            ApplyLogFilter();
        }
        catch (OperationCanceledException)
        {
            // 切换日志文件时取消上一次读取。
        }
        catch (Exception ex)
        {
            LogText = Loc.F("MsgLogReadFailed", "Failed to read log: {0}", ex.Message);
            ApplyLogFilter();
        }
    }

    partial void OnSelectedLogFileChanged(string? value) => _ = RefreshLogAsync();
    partial void OnSelectedLogLevelChanged(QualityOption<string>? value) => ApplyLogFilter();
    partial void OnLogKeywordChanged(string value) => ApplyLogFilter();

    private void ApplyLogFilter()
    {
        string level = SelectedLogLevel?.Value ?? "ALL";
        string keyword = (LogKeyword ?? string.Empty).Trim();
        var lines = (LogText ?? string.Empty).Split('\n');
        var filtered = lines.Where(line =>
            (level == "ALL" || LogLineLevel(line) == level)
            && (keyword.Length == 0 || line.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        FilteredLogText = string.Join(Environment.NewLine, filtered);
    }

    private static string LogLineLevel(string line)
    {
        string upper = line.ToUpperInvariant();
        if (upper.Contains("[ERR]") || upper.Contains("[ERROR]") || upper.Contains(" ERROR ")) return "ERROR";
        if (upper.Contains("[WRN]") || upper.Contains("[WARN]") || upper.Contains("[WARNING]") || upper.Contains(" WARNING ")) return "WARN";
        if (upper.Contains("[DBG]") || upper.Contains("[DEBUG]") || upper.Contains(" DEBUG ")) return "DEBUG";
        return "INFO";
    }

    private void RefreshLogFiles()
    {
        var files = LogTailReader.ListLogFiles(App.LogDirectory);
        string? current = SelectedLogFile;

        _logPaths.Clear();
        LogFiles.Clear();
        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            _logPaths[name] = file;
            LogFiles.Add(name);
        }

        SelectedLogFile = current != null && _logPaths.ContainsKey(current)
            ? current
            : LogFiles.FirstOrDefault();

        if (SelectedLogFile == null)
        {
            LogText = Loc.T("OpsLogEmpty", "No log files yet.");
            SelectedLogInfoText = string.Empty;
            ApplyLogFilter();
        }
        else
        {
            SelectedLogInfoText = BuildLogFileInfo(SelectedLogFile);
        }
    }

    private string BuildLogFileInfo(string name)
    {
        if (!_logPaths.TryGetValue(name, out var path)) return name;
        var file = new FileInfo(path);
        return file.Exists
            ? Loc.F("OpsLogFileInfo", "{0} · {1:0.0} KB · {2:yyyy-MM-dd HH:mm}",
                name, file.Length / 1024.0, file.LastWriteTime)
            : name;
    }

    [RelayCommand]
    private void OpenLogFileLocation()
    {
        if (string.IsNullOrWhiteSpace(SelectedLogFile)) return;
        if (!_logPaths.TryGetValue(SelectedLogFile, out var path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        string dir = App.LogDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        try
        {
            string dir = Path.Combine(
                string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
                "Diagnostics");

            var csvLabels = new DiagnosticsExporter.DiagnosticsCsvLabels(
                Loc.T("ColEventTime", "Time"),
                Loc.T("ColDevice", "Device"),
                Loc.T("QaAlertColKind", "Kind"),
                Loc.T("ColEventMessage", "Details"));

            string path = await _diagnostics.ExportAsync(
                dir, App.LogDirectory, ReportTextsProvider.SoftwareVersion, csvLabels);

            if (_audit != null)
                await _audit.LogAsync(AuditActions.ExportDiagnostics, Path.GetFileName(path));

            var open = UiNotifier.ShowDialog(
                null,
                Loc.F("MsgDiagnosticsDone", "Diagnostics package created:\n{0}\n\nOpen the folder now?", path),
                Loc.T("BtnExportDiagnostics", "Export Diagnostics"),
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Information);

            if (open == System.Windows.MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgDiagnosticsFailed", "Diagnostics export failed: {0}", ex.Message));
        }
    }
}
