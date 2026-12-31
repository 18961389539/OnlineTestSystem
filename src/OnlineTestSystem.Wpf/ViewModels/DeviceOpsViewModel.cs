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
                    DeviceKind.Electric => Loc.T("DevElectric", "Power meter (ZWD415)"),
                    DeviceKind.TempHumi => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
                    DeviceKind.PowerSupply => Loc.T("DevPowerSupply", "DC power supply (PSU)"),
                    DeviceKind.AcPowerSource => Loc.T("DevAcPowerSource", "AC power source (PA63000)"),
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
        DeviceKind.Electric => Loc.T("DevElectric", "Power meter (ZWD415)"),
        DeviceKind.TempHumi => Loc.T("DevTempHumi", "Temp/Humidity (BDSWL)"),
        DeviceKind.PowerSupply => Loc.T("DevPowerSupply", "DC power supply (PSU)"),
        DeviceKind.AcPowerSource => Loc.T("DevAcPowerSource", "AC power source (PA63000)"),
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

    public void Dispose()
    {
        PausePolling();
        _logLoadCts?.Cancel();
        _logLoadCts?.Dispose();
        App.LanguageChanged -= OnLanguageChanged;
    }
}
