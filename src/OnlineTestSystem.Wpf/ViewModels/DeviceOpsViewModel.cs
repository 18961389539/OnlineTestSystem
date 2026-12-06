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

namespace OnlineTestSystem.Wpf.ViewModels;

public partial class DeviceHealthItem : ObservableObject
{
    public DeviceKind Device { get; }

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _port = string.Empty;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isMock;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _lastFrameText = string.Empty;
    [ObservableProperty] private string _statsText = string.Empty;
    [ObservableProperty] private string _lastError = string.Empty;

    public DeviceHealthItem(DeviceKind device) => Device = device;

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);

    partial void OnLastErrorChanged(string value) => OnPropertyChanged(nameof(HasError));

    public void Apply(DeviceHealthSnapshot snapshot, bool isMock)
    {
        IsMock = isMock;
        Port = isMock ? Loc.T("OpsMockPort", "Mock · no cable") : snapshot.Port;
        IsConnected = isMock || snapshot.IsConnected;
        StatusText = isMock
            ? Loc.T("OpsMockOnline", "Simulated · Online")
            : Loc.T(snapshot.IsConnected ? "OpsOnline" : "OpsOffline",
                snapshot.IsConnected ? "Online" : "Offline");
        LastFrameText = isMock
            ? Loc.T("OpsMockStream", "Simulated data stream")
            : snapshot.LastFrameAt is { } at
                ? Loc.F("OpsLastFrame", "Last reply: {0}", at.ToLocalTime().ToString("HH:mm:ss"))
                : Loc.T("OpsNever", "No reply yet");
        StatsText = isMock
            ? Loc.T("OpsMockStats", "Serial port not required")
            : Loc.F("OpsStats", "Drops {0} · Errors {1}", snapshot.DisconnectCount, snapshot.ErrorCount);
        LastError = isMock ? string.Empty : snapshot.LastError;
    }
}

public sealed record BackupFileItem(string Name, string TimeText, string SizeText);

/// <summary>设备运维页：健康状态、断线事件、数据库备份、诊断包与日志查看。</summary>
public partial class DeviceOpsViewModel : ObservableObject, IDisposable
{
    private readonly OnlineTestRepository _repo;
    private readonly HardwareManager _hardware;
    private readonly TestEngine _engine;
    private readonly DeviceHealthMonitor _monitor;
    private readonly DatabaseBackupService _backup;
    private readonly DatabaseRestoreService? _restore;
    private readonly DiagnosticsExporter _diagnostics;
    private readonly AuditLogger? _audit;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, string> _logPaths = new(StringComparer.OrdinalIgnoreCase);

    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public ObservableCollection<DeviceHealthItem> Devices { get; } = new();
    public ObservableCollection<DeviceEvent> Events { get; } = new();
    /// <summary>事件列表为空时展示统一空状态。</summary>
    public bool HasEvents => Events.Count > 0;
    public ObservableCollection<BackupFileItem> Backups { get; } = new();
    public ObservableCollection<string> LogFiles { get; } = new();
    public ObservableCollection<QualityOption<string>> LogLevels { get; } = new();

    [ObservableProperty] private bool _autoReconnect = true;
    [ObservableProperty] private bool _autoBackup = true;
    [ObservableProperty] private int _backupRetention = 14;

    [ObservableProperty] private string _databasePath = string.Empty;
    [ObservableProperty] private string _databaseSizeText = "—";
    [ObservableProperty] private string _lastBackupText = "—";
    [ObservableProperty] private string _lastRestoreText = "—";
    [ObservableProperty] private string _backupCountText = "0";
    [ObservableProperty] private string _lastErrorText = string.Empty;
    [ObservableProperty] private bool _isTesting;

    [ObservableProperty] private string? _selectedLogFile;
    [ObservableProperty] private string _logText = string.Empty;
    [ObservableProperty] private string _filteredLogText = string.Empty;
    [ObservableProperty] private QualityOption<string>? _selectedLogLevel;
    [ObservableProperty] private string _logKeyword = string.Empty;
    [ObservableProperty] private bool _autoScrollLog = true;
    [ObservableProperty] private string _eventsSummary = string.Empty;

    public DeviceOpsViewModel(
        OnlineTestRepository repo,
        HardwareManager hardware,
        TestEngine engine,
        DeviceHealthMonitor monitor,
        DatabaseBackupService backup,
        DiagnosticsExporter diagnostics,
        AuditLogger? audit = null,
        DatabaseRestoreService? restore = null)
    {
        _repo = repo;
        _hardware = hardware;
        _engine = engine;
        _monitor = monitor;
        _backup = backup;
        _diagnostics = diagnostics;
        _audit = audit;
        _restore = restore;

        Events.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasEvents));
        RebuildLogLevels();
        App.LanguageChanged += OnLanguageChanged;

        foreach (var device in Enum.GetValues<DeviceKind>())
        {
            var item = new DeviceHealthItem(device)
            {
                Name = device switch
                {
                    DeviceKind.Io => Loc.T("DevIo", "IO board (4I4D)"),
                    DeviceKind.Pressure => Loc.T("DevPressure", "Vacuum gauge (218A)"),
                    DeviceKind.Electric => Loc.T("DevElectric", "Power meter (871XC)"),
                    DeviceKind.TempHumi => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
                    _ => device.ToString()
                }
            };
            Devices.Add(item);
        }

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _timer.Tick += (_, _) => RefreshDevices();
        _timer.Start();

        RefreshDevices();
    }

    public async Task ActivateAsync()
    {
        var settings = await _repo.GetRuntimeSettingsAsync();
        AutoReconnect = settings.AutoReconnect;
        AutoBackup = settings.AutoBackup;
        BackupRetention = settings.BackupRetention;
        _monitor.ApplySettings(settings);

        await RefreshAllAsync();
    }

    private void OnLanguageChanged(string language)
    {
        RebuildLogLevels();
        RefreshDevices();
        ApplyLogFilter();
    }

    private void RebuildLogLevels()
    {
        string current = SelectedLogLevel?.Value ?? "ALL";
        LogLevels.Clear();
        LogLevels.Add(new QualityOption<string>("ALL", Loc.T("OpsLogAll", "All levels")));
        LogLevels.Add(new QualityOption<string>("DEBUG", Loc.T("OpsLogDebug", "Debug")));
        LogLevels.Add(new QualityOption<string>("INFO", Loc.T("OpsLogInfo", "Info")));
        LogLevels.Add(new QualityOption<string>("WARN", Loc.T("OpsLogWarn", "Warning")));
        LogLevels.Add(new QualityOption<string>("ERROR", Loc.T("OpsLogError", "Error")));
        SelectedLogLevel = LogLevels.FirstOrDefault(x => x.Value == current) ?? LogLevels[0];
    }

    private void RefreshDevices()
    {
        var snapshots = _monitor.GetSnapshot();
        foreach (var item in Devices)
        {
            var snapshot = snapshots.FirstOrDefault(x => x.Device == item.Device);
            if (snapshot != null) item.Apply(snapshot, _hardware.UseMock);
        }

        IsTesting = _engine.IsTesting;
    }

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        RefreshDevices();
        await RefreshEventsAsync();
        await RefreshBackupsAsync();
        RefreshLogFiles();
    }

    private async Task RefreshEventsAsync()
    {
        var list = await _repo.QueryDeviceEventsAsync(200);
        Events.Clear();
        foreach (var item in list) Events.Add(item);

        EventsSummary = Loc.F("OpsEventCount", "{0} event(s)", list.Count);
        LastErrorText = list.FirstOrDefault(x => x.Kind == nameof(DeviceEventKind.Error))?.Message ?? string.Empty;
    }

    private async Task RefreshBackupsAsync()
    {
        var info = await _backup.GetInfoAsync();
        DatabasePath = info.Path;
        DatabaseSizeText = info.SizeText;

        var backups = DatabaseBackupService.ListBackups(GetBackupDirectory());
        Backups.Clear();
        foreach (var file in backups.Take(10))
            Backups.Add(new BackupFileItem(file.Name, file.LastWriteTime.ToString("MM-dd HH:mm"), FormatSize(file.Length)));

        BackupCountText = backups.Count.ToString();
        LastBackupText = backups.Count > 0 ? backups[0].LastWriteTime.ToString("yyyy-MM-dd HH:mm") : "—";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B"
    };

    private static string GetBackupDirectory()
        => Path.Combine(
            string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
            "Backup");

    private static string GetRestoreDirectory()
        => Path.Combine(
            string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
            "RestoreDrill");

    [RelayCommand]
    private async Task ReconnectAsync(DeviceHealthItem? item)
    {
        if (item == null) return;

        if (_engine.IsTesting)
        {
            UiNotifier.Info(Loc.T("OpsTestingHint", "A test is running; reconnect is disabled."));
            return;
        }

        var result = await _hardware.ReconnectAsync(item.Device);
        if (result.Success)
            UiNotifier.Success(Loc.F("MsgReconnectOk", "{0} reconnected.", item.Name));
        else
            UiNotifier.Warning(Loc.F("MsgReconnectFail", "{0} still offline: {1}", item.Name, result.Message));

        if (_audit != null)
            await _audit.LogAsync(AuditActions.ReconnectDevice, item.Device.ToString(),
                detail: result.Success ? "ok" : result.Message, success: result.Success);

        RefreshDevices();
        await RefreshEventsAsync();
    }

    [RelayCommand]
    private async Task RunSelfTestAsync()
    {
        if (_engine.IsTesting)
        {
            UiNotifier.Info(Loc.T("OpsTestingHint", "A test is running; reconnect is disabled."));
            return;
        }

        var results = await _monitor.RunSelfTestAsync();
        int ok = results.Count(x => x.Success);

        if (_audit != null)
            await _audit.LogAsync(AuditActions.DeviceSelfTest, "devices",
                detail: $"{ok}/{results.Count} online", success: ok == results.Count);

        UiNotifier.ShowDialog(
            null,
            Loc.F("MsgSelfTestResult", "Self-test finished: {0}/{1} device(s) online.\n{2}",
                ok, results.Count,
                string.Join("\n", results.Select(x => $"{x.Device}: {(x.Success ? "OK" : x.Message)}"))),
            Loc.T("BtnSelfTest", "Self-test"),
            System.Windows.MessageBoxButton.OK,
            ok == results.Count ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);

        RefreshDevices();
        await RefreshEventsAsync();
    }

    [RelayCommand]
    private async Task BackupNowAsync()
    {
        try
        {
            string path = await _backup.BackupAsync(GetBackupDirectory());
            DatabaseBackupService.Prune(GetBackupDirectory(), BackupRetention);
            await RefreshBackupsAsync();
            UiNotifier.Success(Loc.F("MsgBackupDone", "Backup created: {0}", Path.GetFileName(path)));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.DatabaseBackup, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgBackupFailed", "Backup failed: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task VerifyRestoreAsync()
    {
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

        var result = await _restore.VerifyAsync(dialog.FileName, GetRestoreDirectory());
        string fileName = Path.GetFileName(dialog.FileName);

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
                    fileName, result.Error ?? "unknown error"),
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
    private void OpenBackupFolder()
    {
        string dir = GetBackupDirectory();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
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

    [RelayCommand]
    private async Task ClearEventsAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.T("MsgClearEventsConfirm", "Clear all device events? This cannot be undone."),
            Loc.T("BtnClearEvents", "Clear"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        int deleted = await _repo.ClearDeviceEventsAsync();
        await RefreshEventsAsync();
        UiNotifier.Success(Loc.F("MsgEventsCleared", "Cleared {0} event(s).", deleted));

        if (_audit != null)
            await _audit.LogAsync(AuditActions.ClearDeviceEvents, "device_event", detail: $"{deleted} event(s) removed");
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;

        var settings = await _repo.GetRuntimeSettingsAsync();
        var before = new
        {
            settings.AutoReconnect,
            settings.AutoBackup,
            settings.BackupRetention
        };

        settings.AutoReconnect = AutoReconnect;
        settings.AutoBackup = AutoBackup;
        settings.BackupRetention = Math.Clamp(BackupRetention, 1, 365);
        BackupRetention = settings.BackupRetention;

        var after = new
        {
            settings.AutoReconnect,
            settings.AutoBackup,
            settings.BackupRetention
        };
        var audit = _audit?.Create(AuditActions.SaveMaintenanceSettings, "runtime_settings", before, after);

        try
        {
            // 维护设置与审计同事务：审计写不进去时设置不会单独生效。
            await _repo.SaveRuntimeSettingsWithAuditAsync(settings, audit);
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgOpsSaveFailed", "Save failed: {0}", ex.Message));
            return;
        }

        _monitor.ApplySettings(settings);
        UiNotifier.Success(Loc.T("MsgOpsSaved", "Maintenance settings saved."));

        if (_audit != null && audit != null)
            await _audit.AnchorAsync(audit);
    }

    [RelayCommand]
    private void RefreshLog()
    {
        if (string.IsNullOrWhiteSpace(SelectedLogFile))
        {
            LogText = Loc.T("OpsLogEmpty", "No log files yet.");
            ApplyLogFilter();
            return;
        }
        if (!_logPaths.TryGetValue(SelectedLogFile, out var path)) return;
        LogText = LogTailReader.ReadTail(path, 500);
        ApplyLogFilter();
    }

    partial void OnSelectedLogFileChanged(string? value) => RefreshLog();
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
            ApplyLogFilter();
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        App.LanguageChanged -= OnLanguageChanged;
    }
}
