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
    [ObservableProperty] private string _uptimeText = string.Empty;
    [ObservableProperty] private DeviceDataFreshness _freshness = DeviceDataFreshness.Unknown;

    public DeviceHealthItem(DeviceKind device) => Device = device;

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);

    partial void OnLastErrorChanged(string value) => OnPropertyChanged(nameof(HasError));

    public void Apply(DeviceHealthSnapshot snapshot, bool isMock)
    {
        IsMock = isMock;
        Port = isMock ? Loc.T("OpsMockPort", "Mock · no cable") : snapshot.Port;
        IsConnected = isMock || snapshot.IsConnected;
        Freshness = isMock ? DeviceDataFreshness.Idle : snapshot.Freshness;

        StatusText = isMock
            ? Loc.T("OpsMockOnline", "Simulated · Online")
            : !snapshot.IsConnected
                ? Loc.T("OpsOffline", "Offline")
                : snapshot.Freshness switch
                {
                    DeviceDataFreshness.Fresh => Loc.T("OpsDataFresh", "Online · Data OK"),
                    DeviceDataFreshness.Warning => Loc.T("OpsDataWarning", "Online · Data delayed"),
                    DeviceDataFreshness.Stale => Loc.T("OpsDataStale", "Online · No data"),
                    _ => Loc.T("OpsOnline", "Online")
                };

        LastFrameText = isMock
            ? Loc.T("OpsMockStream", "Simulated data stream")
            : snapshot.LastFrameAt is { } at
                ? Loc.F("OpsLastFrameAgo", "Last reply: {0}", FormatAge(at))
                : Loc.T("OpsNever", "No reply yet");
        StatsText = isMock
            ? Loc.T("OpsMockStats", "Serial port not required")
            : Loc.F("OpsStats", "Drops {0} · Errors {1}", snapshot.DisconnectCount, snapshot.ErrorCount);
        UptimeText = isMock
            ? Loc.T("OpsMockUptime", "Simulated session")
            : snapshot.LastChangedAt is { } changed
                ? Loc.F("OpsSince", "Since {0}", changed.ToLocalTime().ToString("MM-dd HH:mm"))
                : string.Empty;
        LastError = isMock ? string.Empty : snapshot.LastError;
    }

    private static string FormatAge(DateTimeOffset at)
    {
        TimeSpan age = DateTimeOffset.Now - at;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        if (age.TotalSeconds < 60)
            return Loc.F("OpsAgoSeconds", "{0} s ago", Math.Max(0, (int)age.TotalSeconds));
        if (age.TotalMinutes < 60)
            return Loc.F("OpsAgoMinutes", "{0} min ago", (int)age.TotalMinutes);
        return Loc.F("OpsAgoHours", "{0} h ago", (int)age.TotalHours);
    }
}

public sealed record BackupFileItem(string Name, string TimeText, string SizeText, string FullPath);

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
    private readonly DemoDataService? _demo;
    private readonly DeviceEventArchiveService? _eventArchive;
    private readonly AuditLogger? _audit;
    private readonly ApplicationLifetimeService? _lifetime;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _eventTimer;
    private readonly Dictionary<string, string> _logPaths = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _logLoadCts;

    public Func<bool>? EnsureAdminUnlocked { get; set; }

    public ObservableCollection<DeviceHealthItem> Devices { get; } = new();
    public ObservableCollection<DeviceEvent> Events { get; } = new();
    public ObservableCollection<QualityOption<string>> EventDeviceOptions { get; } = new();
    public ObservableCollection<QualityOption<string>> EventKindOptions { get; } = new();
    private readonly List<DeviceEvent> _allEvents = new();
    private int _totalEventCount;
    /// <summary>事件列表为空时展示统一空状态。</summary>
    public bool HasEvents => Events.Count > 0;
    public ObservableCollection<BackupFileItem> Backups { get; } = new();
    public ObservableCollection<string> LogFiles { get; } = new();
    public ObservableCollection<QualityOption<string>> LogLevels { get; } = new();

    [ObservableProperty] private bool _autoReconnect = true;
    [ObservableProperty] private bool _autoBackup = true;
    [ObservableProperty] private int _backupRetention = 14;
    [ObservableProperty] private int _backupIntervalHours = 24;
    /// <summary>界面编辑值：持久化前的备份目录；空表示导出目录下的 Backup。</summary>
    [ObservableProperty] private string _backupDirectory = string.Empty;

    [ObservableProperty] private string _databasePath = string.Empty;
    [ObservableProperty] private string _databaseSizeText = "—";
    [ObservableProperty] private string _lastBackupText = "—";
    [ObservableProperty] private string _lastRestoreText = "—";
    [ObservableProperty] private string _backupCountText = "0";
    [ObservableProperty] private string _backupWarningText = string.Empty;
    [ObservableProperty] private string _backupFreeSpaceText = string.Empty;
    [ObservableProperty] private BackupFileItem? _selectedBackup;
    public bool HasBackupWarning => !string.IsNullOrWhiteSpace(BackupWarningText);
    partial void OnBackupWarningTextChanged(string value) => OnPropertyChanged(nameof(HasBackupWarning));
    [ObservableProperty] private string _lastErrorText = string.Empty;
    [ObservableProperty] private bool _isTesting;

    [ObservableProperty] private string? _selectedLogFile;
    [ObservableProperty] private string _logText = string.Empty;
    [ObservableProperty] private string _filteredLogText = string.Empty;
    [ObservableProperty] private QualityOption<string>? _selectedLogLevel;
    [ObservableProperty] private string _logKeyword = string.Empty;
    [ObservableProperty] private bool _autoScrollLog = true;
    [ObservableProperty] private bool _autoRefreshLog = true;
    [ObservableProperty] private string _logInfoText = string.Empty;
    [ObservableProperty] private string _selectedLogInfoText = string.Empty;
    [ObservableProperty] private string _eventsSummary = string.Empty;
    [ObservableProperty] private QualityOption<string>? _selectedEventDevice;
    [ObservableProperty] private QualityOption<string>? _selectedEventKind;
    [ObservableProperty] private string _eventKeyword = string.Empty;
    [ObservableProperty] private bool _autoRefreshEvents = true;
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private bool _isBusy;

    /// <summary>主从布局：左列选中的设备，右侧详情与该设备的事件都跟着它走。</summary>
    [ObservableProperty] private DeviceHealthItem? _selectedDevice;
    public bool HasSelectedDevice => SelectedDevice is not null;

    /// <summary>选中设备即联动事件筛选，避免“设备选择”和“事件过滤”两套逻辑并存。</summary>
    partial void OnSelectedDeviceChanged(DeviceHealthItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedDevice));
        if (value is null) return;

        var option = EventDeviceOptions.FirstOrDefault(
            x => string.Equals(x.Value, value.Device.ToString(), StringComparison.OrdinalIgnoreCase));
        if (option is not null) SelectedEventDevice = option;
    }

    // ── 演示数据（仅用于历史/质量页演示与培训，按 DEMO- 前缀识别）──────────
    [ObservableProperty] private int _demoDays = 7;
    [ObservableProperty] private int _demoRecordsPerDay = 100;
    [ObservableProperty] private string _demoInfoText = string.Empty;
    [ObservableProperty] private bool _demoBusy;

    public DeviceOpsViewModel(
        OnlineTestRepository repo,
        HardwareManager hardware,
        TestEngine engine,
        DeviceHealthMonitor monitor,
        DatabaseBackupService backup,
        DiagnosticsExporter diagnostics,
        AuditLogger? audit = null,
        DatabaseRestoreService? restore = null,
        DemoDataService? demo = null,
        DeviceEventArchiveService? eventArchive = null,
        ApplicationLifetimeService? lifetime = null)
    {
        _repo = repo;
        _hardware = hardware;
        _engine = engine;
        _monitor = monitor;
        _backup = backup;
        _diagnostics = diagnostics;
        _audit = audit;
        _restore = restore;
        _demo = demo;
        _eventArchive = eventArchive;
        _lifetime = lifetime;

        Events.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasEvents));
        RebuildLogLevels();
        RebuildEventFilters();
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

        _eventTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _eventTimer.Tick += async (_, _) =>
        {
            if (AutoRefreshEvents) await RefreshEventsSafelyAsync();
            if (AutoRefreshLog) await RefreshLogAsync();
        };

        RefreshDevices();
        SelectedDevice = Devices.FirstOrDefault();
    }

    public void StartPolling()
    {
        if (!_timer.IsEnabled) _timer.Start();
        if (!_eventTimer.IsEnabled) _eventTimer.Start();
    }

    public void PausePolling()
    {
        _timer.Stop();
        _eventTimer.Stop();
    }

    public async Task ActivateAsync()
    {
        try
        {
            var settings = await _repo.GetRuntimeSettingsAsync();
            AutoReconnect = settings.AutoReconnect;
            AutoBackup = settings.AutoBackup;
            BackupRetention = settings.BackupRetention;
            BackupIntervalHours = settings.BackupIntervalHours;
            BackupDirectory = settings.BackupDirectory;
            _monitor.ApplySettings(settings);
            StartPolling();

            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgRefreshFailed", "Refresh failed: {0}", ex.Message));
        }
    }

    private void OnLanguageChanged(string language)
    {
        RebuildLogLevels();
        RebuildEventFilters();
        foreach (var item in Devices)
            item.Name = DeviceLabel(item.Device);
        RefreshDevices();
        ApplyLogFilter();
        _ = RefreshEventsSafelyAsync();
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
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            RefreshDevices();
            await RefreshEventsAsync();
            await RefreshBackupsAsync();
            RefreshLogFiles();
            await RefreshDemoInfoAsync();
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgRefreshFailed", "Refresh failed: {0}", ex.Message));
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void RebuildEventFilters()
    {
        string currentDevice = SelectedEventDevice?.Value ?? "ALL";
        string currentKind = SelectedEventKind?.Value ?? "ALL";

        EventDeviceOptions.Clear();
        EventDeviceOptions.Add(new QualityOption<string>("ALL", Loc.T("OpsFilterAllDevices", "All devices")));
        foreach (var device in Enum.GetValues<DeviceKind>())
            EventDeviceOptions.Add(new QualityOption<string>(device.ToString(), DeviceLabel(device)));

        EventKindOptions.Clear();
        EventKindOptions.Add(new QualityOption<string>("ALL", Loc.T("OpsFilterAllTypes", "All types")));
        foreach (var kind in Enum.GetValues<DeviceEventKind>())
            EventKindOptions.Add(new QualityOption<string>(kind.ToString(), EventKindLabel(kind)));

        SelectedEventDevice = EventDeviceOptions.FirstOrDefault(x => x.Value == currentDevice) ?? EventDeviceOptions[0];
        SelectedEventKind = EventKindOptions.FirstOrDefault(x => x.Value == currentKind) ?? EventKindOptions[0];
    }

    private static string DeviceLabel(DeviceKind device) => device switch
    {
        DeviceKind.Io => Loc.T("DevIo", "IO board (4I4D)"),
        DeviceKind.Pressure => Loc.T("DevPressure", "Vacuum gauge (218A)"),
        DeviceKind.Electric => Loc.T("DevElectric", "Power meter (871XC)"),
        DeviceKind.TempHumi => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
        _ => device.ToString()
    };

    private static string EventKindLabel(DeviceEventKind kind) => kind switch
    {
        DeviceEventKind.Disconnected => Loc.T("EvtDisconnected", "Disconnected"),
        DeviceEventKind.Reconnected => Loc.T("EvtReconnected", "Reconnected"),
        DeviceEventKind.Error => Loc.T("EvtError", "Communication error"),
        DeviceEventKind.SelfTest => Loc.T("EvtSelfTest", "Self-test"),
        DeviceEventKind.NoData => Loc.T("EvtNoData", "No data"),
        _ => kind.ToString()
    };

    private async Task RefreshEventsSafelyAsync()
    {
        try
        {
            await RefreshEventsAsync();
        }
        catch
        {
            // 后台自动刷新失败不打断页面；用户手动刷新时会看到具体错误。
        }
    }

    private async Task RefreshEventsAsync()
    {
        var list = await _repo.QueryDeviceEventsAsync(1000);
        int total = await _repo.CountDeviceEventsAsync();
        _allEvents.Clear();
        _allEvents.AddRange(list);
        _totalEventCount = total;
        ApplyEventFilter();

        LastErrorText = list.FirstOrDefault(x =>
            x.Kind == nameof(DeviceEventKind.Error) || x.Kind == nameof(DeviceEventKind.NoData))?.Message ?? string.Empty;
    }

    private void ApplyEventFilter()
    {
        string device = SelectedEventDevice?.Value ?? "ALL";
        string kind = SelectedEventKind?.Value ?? "ALL";
        string keyword = (EventKeyword ?? string.Empty).Trim();

        var filtered = _allEvents.Where(x =>
            (device == "ALL" || string.Equals(x.Device, device, StringComparison.OrdinalIgnoreCase))
            && (kind == "ALL" || string.Equals(x.Kind, kind, StringComparison.OrdinalIgnoreCase))
            && (keyword.Length == 0 || x.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase)));

        Events.Clear();
        foreach (var item in filtered) Events.Add(item);

        EventsSummary = Loc.F("OpsEventSummary", "Showing {0} / {1} · total {2}",
            Events.Count, _allEvents.Count, _totalEventCount);
    }

    partial void OnSelectedEventDeviceChanged(QualityOption<string>? value) => ApplyEventFilter();
    partial void OnSelectedEventKindChanged(QualityOption<string>? value) => ApplyEventFilter();
    partial void OnEventKeywordChanged(string value) => ApplyEventFilter();

    private async Task RefreshDemoInfoAsync()
    {
        if (_demo == null)
        {
            DemoInfoText = string.Empty;
            return;
        }

        var info = await _demo.GetInfoAsync();
        DemoInfoText = info.HasData
            ? Loc.F("MsgDemoInfo", "{0} demo record(s) · {1} ~ {2}",
                info.RecordCount, info.From!.Value.ToString("d"), info.To!.Value.ToString("d"))
            : Loc.T("MsgDemoNone", "No demo records.");
    }

    private async Task RefreshBackupsAsync()
    {
        var info = await _backup.GetInfoAsync();
        DatabasePath = info.Path;
        DatabaseSizeText = info.SizeText;

        var backups = DatabaseBackupService.ListBackups(GetBackupDirectory());
        Backups.Clear();
        foreach (var file in backups.Take(10))
            Backups.Add(new BackupFileItem(
                file.Name, file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"), FormatSize(file.Length), file.FullName));

        BackupCountText = backups.Count.ToString();
        LastBackupText = backups.Count > 0 ? backups[0].LastWriteTime.ToString("yyyy-MM-dd HH:mm") : "—";
        BackupWarningText = BuildBackupWarning(info.Path, GetBackupDirectory());
        BackupFreeSpaceText = BuildFreeSpaceText(GetBackupDirectory());
    }

    private static string BuildFreeSpaceText(string backupDirectory)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(backupDirectory)) ?? string.Empty;
            if (root.Length == 0) return string.Empty;
            var drive = new DriveInfo(root);
            return drive.IsReady
                ? Loc.F("MsgBackupFreeSpace", "Free space: {0:0.0} GB", drive.AvailableFreeSpace / 1024.0 / 1024 / 1024)
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string BuildBackupWarning(string databasePath, string backupDirectory)
    {
        try
        {
            string dbRoot = Path.GetPathRoot(Path.GetFullPath(databasePath)) ?? string.Empty;
            string backupRoot = Path.GetPathRoot(Path.GetFullPath(backupDirectory)) ?? string.Empty;
            if (dbRoot.Length > 0 && string.Equals(dbRoot, backupRoot, StringComparison.OrdinalIgnoreCase))
                return Loc.T("MsgBackupSameDiskWarning",
                    "Backup and database are on the same disk; use a separate disk or network path.");
        }
        catch
        {
            // 路径解析失败时不做提示，备份本身会给出可读错误。
        }

        return string.Empty;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B"
    };

    private string GetBackupDirectory()
        => DatabaseBackupService.ResolveDirectory(BackupDirectory, App.ExportDirectory);

    private static string GetRestoreDirectory()
        => Path.Combine(
            string.IsNullOrWhiteSpace(App.ExportDirectory) ? Path.Combine(AppContext.BaseDirectory, "Exports") : App.ExportDirectory,
            "RestoreDrill");

    [RelayCommand]
    private async Task ReconnectAsync(DeviceHealthItem? item)
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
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
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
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
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_engine.IsTesting)
        {
            UiNotifier.Warning(Loc.T("MsgBackupTesting", "Cannot back up while a test is running."));
            return;
        }

        IsBusy = true;
        try
        {
            // 保留份数必须使用已保存的设置，不能用界面未保存的编辑值做不可逆清理。
            var settings = await _repo.GetRuntimeSettingsAsync();
            BackupRetention = settings.BackupRetention;
            string path = await _backup.BackupAsync(GetBackupDirectory());
            var prune = DatabaseBackupService.PruneDetailed(GetBackupDirectory(), settings.BackupRetention);
            int pruned = prune.Deleted;
            await RefreshBackupsAsync();

            UiNotifier.Success(pruned > 0
                ? Loc.F("MsgBackupDonePruned", "Backup created: {0} ({1} old backup(s) removed)",
                    Path.GetFileName(path), pruned)
                : Loc.F("MsgBackupDone", "Backup created: {0}", Path.GetFileName(path)));

            // 旧备份删不掉（被占用/无权限）说明「保留份数」没生效，磁盘会慢慢被填满，必须让操作员知道。
            if (prune.HasFailures)
            {
                Log.Warning("Backup retention could not delete {Count} old backup(s)", prune.Failed);
                UiNotifier.Warning(Loc.F("MsgBackupPruneSkipped",
                    "Backup created, but {0} old backup(s) could not be deleted (locked or read-only). Retention is not applied to them.",
                    prune.Failed));
            }

            // 备份文件已生成，但审计锚定侧车没写成功：库能恢复，只是完整性校验退化为「库内链尾」。
            // 必须让操作员看到，否则会误以为这份备份的锚定是完整的。
            if (_backup.LastBackupWarning != null)
            {
                Log.Warning("Backup created without audit anchor: {Warning}", _backup.LastBackupWarning);
                UiNotifier.Warning(_backup.LastBackupWarningKey is { } warningKey
                    ? Loc.F(warningKey, _backup.LastBackupWarning, _backup.LastBackupWarningDetail ?? string.Empty)
                    : Loc.T("MsgBackupAnchorMissing",
                        "Backup created, but the audit anchor sidecar is missing. Integrity check for this backup will rely on the audit chain inside the database only."));
            }

            if (_audit != null)
                await _audit.LogAsync(AuditActions.DatabaseBackup, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgBackupFailed", "Backup failed: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task VerifyRestoreAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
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

        await VerifyBackupAsync(dialog.FileName);
    }

    [RelayCommand]
    private async Task VerifySelectedBackupAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_restore == null)
        {
            UiNotifier.Warning(Loc.T("MsgRestoreUnavailable", "Restore verification is not available."));
            return;
        }
        if (SelectedBackup == null)
        {
            UiNotifier.Info(Loc.T("MsgSelectBackup", "Select a backup first."));
            return;
        }

        await VerifyBackupAsync(SelectedBackup.FullPath);
    }

    [RelayCommand]
    private async Task RestoreSelectedBackupAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_restore == null || SelectedBackup == null)
        {
            UiNotifier.Info(Loc.T("MsgSelectBackup", "Select a backup first."));
            return;
        }
        if (_engine.IsTesting)
        {
            UiNotifier.Warning(Loc.T("OpsTestingHint", "A test is running; reconnect is disabled."));
            return;
        }

        var first = UiNotifier.ShowDialog(
            null,
            Loc.F("MsgRestoreSelectedConfirm",
                "Restore backup {0} to the production database? The current database will be backed up first, and the application will close.",
                SelectedBackup.Name),
            Loc.T("BtnRestoreSelectedBackup", "Restore selected backup"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (first != System.Windows.MessageBoxResult.Yes) return;

        var second = UiNotifier.ShowDialog(
            null,
            Loc.T("MsgRestoreSelectedSecondConfirm",
                "Second confirmation: the production database will be replaced. Continue?"),
            Loc.T("BtnRestoreSelectedBackup", "Restore selected backup"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (second != System.Windows.MessageBoxResult.Yes) return;

        bool lifecyclePaused = false;
        IsBusy = true;
        PausePolling();
        try
        {
            if (_lifetime != null)
            {
                await _lifetime.PrepareForDatabaseRestoreAsync();
                lifecyclePaused = true;
            }

            var production = await _backup.GetInfoAsync();
            var result = await _restore.RestoreToProductionAsync(
                SelectedBackup.FullPath,
                production.Path,
                GetRestoreDirectory(),
                Path.Combine(App.ExportDirectory, "PreRestore"));

            if (!result.Success)
            {
                if (_lifetime != null)
                {
                    await _lifetime.ResumeAsync();
                    lifecyclePaused = false;
                    StartPolling();
                }
                UiNotifier.Error(Loc.F("MsgRestoreSelectedFailed", "Restore failed: {0}",
                    Loc.T(result.ErrorKey ?? string.Empty, result.Error ?? "unknown error")));
                return;
            }

            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgRestoreSelectedOk",
                    "Database restored. The application will close and must be restarted.\n\nPre-restore backup:\n{0}",
                    result.PreRestorePath)
                + (string.IsNullOrWhiteSpace(result.Warning)
                    ? string.Empty
                    : "\n\n" + Loc.T("MsgRestoreAnchorWarning", "Audit-anchor warning: ")
                    + Loc.T(result.WarningKey ?? string.Empty, result.Warning)),
                Loc.T("BtnRestoreSelectedBackup", "Restore selected backup"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);

            System.Windows.Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            if (_lifetime != null && lifecyclePaused)
            {
                try
                {
                    await _lifetime.ResumeAsync();
                    StartPolling();
                }
                catch (Exception resumeEx)
                {
                    Log.Error(resumeEx, "Failed to resume application after database restore failure");
                }
            }
            UiNotifier.Error(Loc.F("MsgRestoreSelectedFailed", "Restore failed: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task VerifyBackupAsync(string filePath)
    {
        if (_restore == null) return;

        IsBusy = true;
        try
        {
            await VerifyBackupCoreAsync(filePath);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task VerifyBackupCoreAsync(string filePath)
    {
        if (_restore == null) return;

        var result = await _restore.VerifyAsync(filePath, GetRestoreDirectory());
        string fileName = Path.GetFileName(filePath);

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
                    fileName, Loc.T(result.ErrorKey ?? string.Empty, result.Error ?? "unknown error")),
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
    private void BrowseBackupDirectory()
    {
        string current = GetBackupDirectory();
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc.T("LblBackupDirectory", "Backup directory"),
            InitialDirectory = Directory.Exists(current) ? current : App.ExportDirectory
        };
        if (dialog.ShowDialog() == true) BackupDirectory = dialog.FolderName;
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        string dir = GetBackupDirectory();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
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

    [RelayCommand]
    private async Task ExportEventsAsync()
    {
        if (_eventArchive == null)
        {
            UiNotifier.Warning(Loc.T("MsgEventArchiveUnavailable", "Event archive service is unavailable."));
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _eventArchive.ExportAsync(
                Path.Combine(App.ExportDirectory, "EventArchive"), Events.ToList());
            UiNotifier.Success(Loc.F("MsgEventsExported", "Exported {0} event(s) to {1}.",
                result.Count, Path.GetFileName(result.Path)));
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgEventsExportFailed", "Failed to export events: {0}", ex.Message));
        }
        finally
        {
            IsBusy = false;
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

        string archivedFile = string.Empty;
        int archivedCount = 0;
        if (_eventArchive != null)
        {
            try
            {
                var archive = await _eventArchive.ExportAsync(Path.Combine(App.ExportDirectory, "EventArchive"));
                archivedFile = Path.GetFileName(archive.Path);
                archivedCount = archive.Count;
            }
            catch (Exception ex)
            {
                UiNotifier.Error(Loc.F("MsgEventArchiveFailed", "Failed to archive events, clear aborted: {0}", ex.Message));
                return;
            }
        }

        try
        {
            int deleted = await _repo.ClearDeviceEventsAsync();
            await RefreshEventsAsync();

            UiNotifier.Success(_eventArchive != null
                ? Loc.F("MsgEventsArchivedAndCleared", "Archived {0} event(s) to {1} and cleared them.", archivedCount, archivedFile)
                : Loc.F("MsgEventsCleared", "Cleared {0} event(s).", deleted));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.ClearDeviceEvents, "device_event", detail: $"{deleted} event(s) removed");
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgEventsClearFailed", "Failed to clear events: {0}", ex.Message));
        }
    }

    [RelayCommand]
    private async Task GenerateDemoDataAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_demo == null)
        {
            UiNotifier.Warning(Loc.T("MsgDemoUnavailable", "Demo data service is unavailable."));
            return;
        }

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.F("MsgDemoGenerateConfirm",
                "Generate demo records for {0} day(s), about {1} per day? They will appear in history and quality statistics and can be cleared at any time.",
                DemoDays, DemoRecordsPerDay),
            Loc.T("BtnGenerateDemoData", "Generate demo data"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        DemoBusy = true;
        try
        {
            var result = await _demo.GenerateAsync(new DemoDataOptions(DemoDays, DemoRecordsPerDay));
            await RefreshDemoInfoAsync();
            UiNotifier.Success(Loc.F("MsgDemoGenerated",
                "Generated {0} demo record(s): {1} OK / {2} NG.", result.Records, result.Ok, result.Ng));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.GenerateDemoData, "testrecord",
                    detail: $"{result.Records} record(s) generated, {result.Ok} OK, {result.Ng} NG");
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgDemoFailed", "Demo data operation failed: {0}", ex.Message));
        }
        finally
        {
            DemoBusy = false;
        }
    }

    [RelayCommand]
    private async Task ClearDemoDataAsync()
    {
        if (EnsureAdminUnlocked != null && !EnsureAdminUnlocked()) return;
        if (_demo == null)
        {
            UiNotifier.Warning(Loc.T("MsgDemoUnavailable", "Demo data service is unavailable."));
            return;
        }

        var confirm = UiNotifier.ShowDialog(
            null,
            Loc.T("MsgDemoClearConfirm",
                "Remove all demo records (SN starting with DEMO-)? Real records are not affected."),
            Loc.T("BtnClearDemoData", "Clear demo data"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        DemoBusy = true;
        try
        {
            int removed = await _demo.ClearAsync();
            await RefreshDemoInfoAsync();
            UiNotifier.Success(Loc.F("MsgDemoCleared", "Removed {0} demo record(s).", removed));

            if (_audit != null)
                await _audit.LogAsync(AuditActions.ClearDemoData, "testrecord",
                    detail: $"{removed} record(s) removed");
        }
        catch (Exception ex)
        {
            UiNotifier.Error(Loc.F("MsgDemoFailed", "Demo data operation failed: {0}", ex.Message));
        }
        finally
        {
            DemoBusy = false;
        }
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
            settings.BackupRetention,
            settings.BackupIntervalHours,
            settings.BackupDirectory
        };

        settings.AutoReconnect = AutoReconnect;
        settings.AutoBackup = AutoBackup;
        settings.BackupRetention = Math.Clamp(BackupRetention, 1, 365);
        settings.BackupIntervalHours = Math.Clamp(BackupIntervalHours, 1, 168);
        settings.BackupDirectory = (BackupDirectory ?? string.Empty).Trim();
        BackupRetention = settings.BackupRetention;
        BackupIntervalHours = settings.BackupIntervalHours;
        BackupDirectory = settings.BackupDirectory;

        var after = new
        {
            settings.AutoReconnect,
            settings.AutoBackup,
            settings.BackupRetention,
            settings.BackupIntervalHours,
            settings.BackupDirectory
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
            string text = await Task.Run(() => LogTailReader.ReadTail(path, 500), cts.Token);
            if (cts.IsCancellationRequested) return;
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

    public void Dispose()
    {
        PausePolling();
        _logLoadCts?.Cancel();
        _logLoadCts?.Dispose();
        App.LanguageChanged -= OnLanguageChanged;
    }
}
