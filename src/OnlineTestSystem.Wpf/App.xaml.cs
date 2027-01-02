using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Data.Db;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Hardware;
using OnlineTestSystem.Hardware.Configuration;
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;
using Serilog;

namespace OnlineTestSystem.Wpf;

public partial class App : Application
{
    private SingleInstanceLock? _instanceLock;
    private CancellationTokenSource? _backfillCts;
    private System.Windows.Threading.DispatcherTimer? _licenseWatchdog;
    private int _licenseWatchdogBusy;
    private static int _licenseFailureHandled;
    public IServiceProvider Services { get; private set; } = null!;

    /// <summary>本机唯一的数据根目录；数据库、日志、导出、备份、Journal/原始数据都在其下。</summary>
    public static StoragePaths Storage { get; private set; } = null!;

    public static string DataRoot => Storage?.Root ?? string.Empty;

    /// <summary>导出文件目录（数据根目录下的 Exports）。</summary>
    public static string ExportDirectory => Storage?.ExportDirectory ?? string.Empty;

    /// <summary>日志目录（数据根目录下的 Logs），供运维页查看日志与打包诊断。</summary>
    public static string LogDirectory => Storage?.LogDirectory ?? string.Empty;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 所有窗口统一按工作区钳制：1366×768 / 150% 缩放下也不会超出屏幕或被裁切。
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded));
        // 触摸屏没有鼠标滚轮：给页面/表格/下拉列表的 ScrollViewer 打开手指拖动滚动。
        TouchScrolling.Register();
        // 宽表 / 长列表的滚动条始终可见：HandyControl 默认悬停才显形，触摸屏与鼠标都难以发现还能滚动。
        ScrollBarAssistant.Register();

        // `--machine-code` 只读取本机机器码用于发证，不碰数据库/硬件，也不占单实例：
        // 必须在数据目录初始化和实例锁之前处理，否则程序正在运行时执行该参数只会看到「已在运行」。
        if (e.Args.Any(a => string.Equals(a, "--machine-code", StringComparison.OrdinalIgnoreCase)))
        {
            string? language = LoadLanguagePreference();
            if (!string.IsNullOrWhiteSpace(language)) ApplyLanguage(language, persist: false);
            ShowMachineCodeDialog();
            Shutdown(0);
            return;
        }

        // 数据根目录必须在任何数据库/日志/硬件初始化之前解析并验证可写。
        // 配置缺失或目录不可写时直接给出明确提示，不静默回退到程序目录或用户目录。
        IConfigurationRoot config;
        StoragePaths storage;
        try
        {
            config = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                .Build();
            storage = StoragePaths.Resolve(config["Storage:DataRoot"], AppContext.BaseDirectory);
            storage.EnsureWritable();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Loc.F("MsgDataRootUnavailable",
                    "Data directory is unavailable or not writable.\n{0}\n\nSet Storage:DataRoot in appsettings.json to a writable local folder and restart.",
                    ex.Message),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        // 单实例锁放在数据根目录：跨 Windows 会话生效，同一个数据根只允许一个进程打开。
        // 主题切换会以"重启"方式生效，旧实例可能还差几百毫秒才退出，这里给它一点时间。
        try
        {
            _instanceLock = SingleInstanceLock.TryAcquire(storage.InstanceLockPath, TimeSpan.FromSeconds(4));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                Loc.F("MsgDataRootUnavailable",
                    "Data directory is unavailable or not writable.\n{0}\n\nSet Storage:DataRoot in appsettings.json to a writable local folder and restart.",
                    ex.Message),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        if (_instanceLock == null)
        {
            UiNotifier.ShowDialog(null, Loc.T("MsgAlreadyRunning", "Online Test System is already running."), Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        Storage = storage;
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(storage.LogDirectory, "app-.log"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        RegisterGlobalExceptionHandlers();
        Log.Information("Data root: {DataRoot}", storage.Root);

        // 通信参数以仓库跟踪的 communication.json 为准：文件在构建时复制到输出目录。
        // 读取失败只记日志并回退数据库设置，不让一个格式错误阻断整个程序启动。
        DeviceCommunicationConfig? communicationConfig = null;
        try
        {
            string communicationPath = CommunicationConfigLoader.DefaultPath;
            communicationConfig = CommunicationConfigLoader.LoadOrDefault(communicationPath);
            if (communicationConfig != null)
                Log.Information("Communication config loaded: {Path}", communicationPath);
            else
                Log.Warning("Communication config not found at {Path}; falling back to database serial settings", communicationPath);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Communication config is invalid; falling back to database serial settings");
        }

        // 主题、字号缩放、语言与提示音只依赖本地偏好，必须在创建任何窗口和 MainViewModel 之前应用：
        // 否则 MainViewModel 会先缓存默认浅色，顶栏主题按钮随后只能切到深色、无法切回；
        // 且闪屏首帧也能立即呈现用户的界面语言，避免英文/德文环境先闪一轮中文。
        ApplyTheme(LoadDarkThemePreference(), persist: false);
        ApplyUiScale(LoadUiScalePreference(), persist: false);
        var savedLanguage = LoadLanguagePreference();
        if (!string.IsNullOrWhiteSpace(savedLanguage))
            ApplyLanguage(savedLanguage, persist: false);
        IsResultSoundEnabled = LoadResultSoundPreference();

        // 机器绑定：在迁移旧数据/创建数据库/硬件/主界面前完成离线签名授权校验；未授权直接退出。
        if (!EnforceMachineBinding(config, storage.Root)) return;

        // 旧布局（程序目录 Data + LocalAppData 杂项目录）首次升级到统一 DataRoot 时自动复制一份；
        // 只复制、不删除旧目录，目标库存在后不再执行。
        if (!await AdoptLegacyDataIfNeededAsync(config, storage))
        {
            Shutdown(-1);
            return;
        }

        string dbPath = storage.DatabasePath;

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(opt =>
            OnlineTestSystem.Data.Db.SqliteRuntimeConfiguration.Configure(opt, dbPath));
        services.AddSingleton<TestRecordIndexBackfillService>();
        services.AddSingleton<ITestRecordIndexBackfillState>(sp => sp.GetRequiredService<TestRecordIndexBackfillService>());
        services.AddSingleton(sp => new OnlineTestRepository(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<TestRecordIndexBackfillService>()));
        services.AddSingleton<ExcelReportExporter>();
        services.AddSingleton<TestReportDataBuilder>();
        services.AddSingleton<PdfReportGenerator>();
        services.AddSingleton<ProfessionalReportService>();
        services.AddSingleton<ProfessionalPdfReportGenerator>();
        services.AddSingleton<LabelPrintService>();
        services.AddSingleton<ConfigPackageService>();
        services.AddSingleton<DatabaseBackupService>();
        services.AddSingleton(sp => new DatabaseMaintenanceService(
            sp.GetRequiredService<DatabaseBackupService>(),
            sp.GetRequiredService<OnlineTestRepository>(),
            dataRoot: storage.Root));
        services.AddSingleton<DatabaseRestoreService>();
        services.AddSingleton(_ => new PendingResultStore(storage.PendingRecordsDirectory));
        // 兼容旧入口：容器内两者指向同一个实例，避免两套待补存目录/两个重放器。
        services.AddSingleton<PendingTestRecordStore>(sp => sp.GetRequiredService<PendingResultStore>());
        services.AddSingleton(_ => new TestRunJournal(storage.JournalDirectory));
        services.AddSingleton(_ => new OnlineTestSystem.Core.Services.TestRunArchiveStore(storage.TestRunArchiveDirectory));
        services.AddSingleton(_ => new RawDataSpoolStore(storage.RawDataSpoolDirectory));
        services.AddSingleton<ResultRecoveryService>();
        services.AddSingleton(sp => new DiskSpaceGuard(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<PendingResultStore>(),
            ReadMinimumFreeDiskSpaceBytes(config)));
        services.AddSingleton<StartupRecoveryService>();
        services.AddSingleton(sp => new DatabaseArchiveService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<DatabaseBackupService>(),
            storage.ArchiveDirectory));
        services.AddSingleton<DatabaseIntegrityService>();
        services.AddSingleton(_ => new MaintenanceStateStore(storage.MaintenanceStatePath));
        services.AddSingleton<DiagnosticsExporter>();
        services.AddSingleton<DeviceHealthMonitor>();
        services.AddSingleton<QualityStatisticsService>();
        services.AddSingleton<DemoDataService>();
        services.AddSingleton<DeviceEventArchiveService>();
        services.AddSingleton<QualityInsightService>();
        services.AddSingleton<QualityAlertService>();
        services.AddSingleton(_ =>
            new QualityTargetStore(Path.Combine(storage.StateDirectory, "QualityTargets.json")));
        services.AddSingleton<QualityAdvancedAnalysisService>();
        services.AddSingleton<QualitySpcService>();
        services.AddSingleton<QualityCurveService>();
        services.AddSingleton(new AuditAnchorStore(storage.AuditAnchorPath));
        services.AddSingleton<AuditService>();
        services.AddSingleton<AuditIntegrityService>();
        services.AddSingleton<ModelReferenceDataService>();
        services.AddSingleton<RecipeFileService>();
        services.AddSingleton<RecipeCraftCardGenerator>();
        services.AddSingleton<AuditLogger>();
        services.AddSingleton(_ => new HardwareManager
        {
            // 与 TestEngine 同机制：按 key 动态查当前语言字典，连接错误提示随界面语言切换。
            Localize = key => Current?.TryFindResource(key) as string,
            CommunicationConfig = communicationConfig
        });
        services.AddSingleton(sp =>
        {
            var hw = sp.GetRequiredService<HardwareManager>();
            return new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource,
                rpmMeter: hw.Rpm)
            {
                // Core 不引用 WPF 资源；按 key 动态查当前语言字典，切换语言后立即生效。
                Localize = key => Current?.TryFindResource(key) as string,
                BeginTestScope = async ct => (IDisposable?)await hw.BeginTestScopeAsync(ct),
                // 断电恢复：运行中写 Running、测量完成写 ResultPending，确认保存后删除。
                Journal = sp.GetRequiredService<TestRunJournal>(),
                ArchiveStore = sp.GetRequiredService<OnlineTestSystem.Core.Services.TestRunArchiveStore>(),
                RawDataSpool = sp.GetRequiredService<RawDataSpoolStore>(),
                ReleasePolicy = sp.GetRequiredService<IProductReleasePolicy>(),
                AllowExpiredCalibration = bool.TryParse(
                    config["Release:AllowExpiredCalibration"], out bool allowExpired) && allowExpired,
                MonitorPolling = ReadMonitorPollingOptions(config),
                PlcReleaseSignal = sp.GetService<IPlcReleaseSignal>(),
                MesQualifiedUpload = sp.GetService<IMesQualifiedUpload>()
            };
        });

        services.AddSingleton<IProductReleasePolicy, ProductReleasePolicy>();
        services.AddSingleton<TestRuntimeCoordinator>();
        services.AddSingleton<TestResultCoordinator>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<ApplicationLifetimeService>();
        services.AddTransient<ModelSettingsViewModel>();
        services.AddTransient<SystemSettingsViewModel>();
        services.AddTransient<CalibrationViewModel>();
        services.AddTransient<HistoryQueryViewModel>();
        services.AddTransient<DeviceDebugViewModel>();
        services.AddSingleton<DeviceOpsViewModel>();
        services.AddSingleton<DatabaseMaintenanceViewModel>();
        services.AddSingleton<QualityStatsViewModel>();

        Services = services.BuildServiceProvider();
        Services.GetRequiredService<AuditService>().AnchorWriteFailed += ex =>
            Log.Warning(ex, "Audit anchor is not advancing; integrity check will report the anchor state");

        var splash = new SplashWindow();
        splash.Show();
        // 先让 Splash 完成首帧渲染，避免建库/连串口期间窗口是白块。
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);

        try
        {
            splash.SetStatus(Loc.T("SplashInitDatabase", "Initializing database..."), 0.15);
            // 老程序同目录若保留 holes.cfg，首次建 BoxA/BoxB 标定档时沿用现场的孔径真空度系数。
            LegacyHolesConfig? legacyHoles = null;
            string legacyHolesPath = Path.Combine(AppContext.BaseDirectory, "holes.cfg");
            if (File.Exists(legacyHolesPath))
            {
                if (LegacyHolesConfig.TryLoad(legacyHolesPath, out LegacyHolesConfig? parsedHoles, out string? holesError))
                {
                    legacyHoles = parsedHoles;
                    Log.Information("Legacy holes.cfg loaded: {Path}", legacyHolesPath);
                }
                else
                {
                    Log.Warning("Legacy holes.cfg ignored ({Path}): {Error}", legacyHolesPath, holesError);
                }
            }
            var factory = Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.InitializeAsync(db, legacyHoles);
            }

            // 把仓库跟踪的通信参数同步到运行设置（数据库只保存副本，Data/ 不入库）。
            await ApplyCommunicationConfigAsync(Services, communicationConfig);

            // 升级前没有链哈希的旧审计在这里一次补齐，后续写入才能继续串链。
            await Services.GetRequiredService<AuditService>().EnsureChainAsync();

            var mainVm = Services.GetRequiredService<MainViewModel>();
            await mainVm.InitializeAsync((text, progress) => splash.SetStatus(text, progress));

            splash.SetStatus(Loc.T("SplashReady", "Ready"), 1.0);
            ApplyLanguage(mainVm.RuntimeSettings.Language);
            // 初始化期间还是默认语言字典，C# 拼接的文案需要按实际语言再刷一遍；
            // 此时主窗口尚未创建，不能依赖 LanguageChanged 的窗口订阅。
            mainVm.RefreshLocalizedText(mainVm.RuntimeSettings.Language);

            // 历史索引回填移到后台：启动阶段只建结构/恢复检查，不再同步扫历史表；
            // 回填期间未完成时仓储历史筛选自动走兼容路径，保证结果正确。
            _backfillCts = new CancellationTokenSource();
            StartHistoryIndexBackfill(Services, _backfillCts.Token);

            splash.Close();

            // 主窗口构造耗时单独落日志：启动优化（功能页按需实例化）前后用真机数据对比。
            var windowWatch = Stopwatch.StartNew();
            var mainWindow = new MainWindow(mainVm, new ServiceProviderViewFactory(Services));
            long windowBuildMs = windowWatch.ElapsedMilliseconds;
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            windowWatch.Restart();
            mainWindow.Show();
            Log.Information(
                "Main window built in {BuildMs} ms and shown in {ShowMs} ms",
                windowBuildMs, windowWatch.ElapsedMilliseconds);

            // 设备健康监控与后台维护：都不阻塞主界面
            Services.GetRequiredService<DeviceHealthMonitor>().Start();
            Services.GetRequiredService<DatabaseMaintenanceService>().Start();
            StartLicenseWatchdog(config);
            await RunStartupMaintenanceAsync();
        }
        catch (Exception ex)
        {
            splash.Close();
            Log.Fatal(ex, "Application startup failed");
            var lifetime = Services?.GetService<ApplicationLifetimeService>();
            if (lifetime != null)
            {
                try { await lifetime.PrepareForExitAsync(); }
                catch (Exception cleanupEx) { Log.Fatal(cleanupEx, "Application startup cleanup also failed"); }
            }
            UiNotifier.ShowDialog(null, Loc.F("MsgStartupFailed", "Startup failed: {0}", ConfigErrorText.Describe(ex)), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    /// <summary>
    /// 将 communication.json 的通信参数写入 runtime_settings，并记录审计。
    /// 仅在字段实际变化时保存，避免每次启动产生无意义审计与写库。
    /// </summary>
    private static async Task ApplyCommunicationConfigAsync(IServiceProvider services, DeviceCommunicationConfig? communicationConfig)
    {
        if (communicationConfig == null) return;
        try
        {
            var repo = services.GetRequiredService<OnlineTestRepository>();
            var before = await repo.GetRuntimeSettingsAsync();
            var current = await repo.GetRuntimeSettingsAsync();
            if (!CommunicationConfigSynchronizer.Apply(current, communicationConfig, out var changes))
                return;

            var auditLogger = services.GetRequiredService<AuditLogger>();
            var audit = auditLogger.Create(
                AuditActions.SaveRuntimeSettings,
                "communication.json",
                before,
                current,
                "communication.json: " + string.Join("; ", changes));
            await repo.SaveRuntimeSettingsWithAuditAsync(current, audit);
            if (audit != null) await auditLogger.AnchorAsync(audit);
            Log.Information("Communication config applied to runtime settings: {Changes}", string.Join("; ", changes));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to apply communication config to runtime settings");
        }
    }

    /// <summary>
    /// 后台分批回填历史派生列：不阻塞启动；生产测试进行中自动让路；
    /// 完成状态持久化后，下次启动只读状态表，不再探测历史表。
    /// </summary>
    private static void StartHistoryIndexBackfill(IServiceProvider services, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var backfill = services.GetRequiredService<TestRecordIndexBackfillService>();
                await backfill.InitializeAsync(ct).ConfigureAwait(false);
                await backfill.RunAsync(ct, () => services.GetRequiredService<TestEngine>().IsTesting)
                    .ConfigureAwait(false);
                var progress = backfill.Progress;
                Log.Information(
                    "History index backfill finished: processed={Processed}, total={Total}",
                    progress.Processed, progress.Total);
            }
            catch (OperationCanceledException)
            {
                // 应用退出或主动取消：已提交批次与进度保留，下次启动继续。
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "History index backfill failed; compatible history query path remains active");
            }
        });
    }

    /// <summary>启动维护：清理过期审计。自动备份由 DatabaseMaintenanceService 在后台按周期执行。</summary>
    private async Task RunStartupMaintenanceAsync()
    {
        try
        {
            var settings = await Services.GetRequiredService<OnlineTestRepository>().GetRuntimeSettingsAsync();
            if (settings.AuditRetentionDays <= 0) return;

            var audit = Services.GetRequiredService<AuditService>();
            int removed = await audit.PruneAsync(settings.AuditRetentionDays);
            if (removed > 0)
                Log.Information("Audit retention removed {Count} record(s) older than {Days} day(s)",
                    removed, settings.AuditRetentionDays);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Startup audit retention failed");
        }
    }

    public static bool IsDarkTheme { get; private set; }
    public static double UiScale { get; private set; } = 1.0;
    public static bool IsResultSoundEnabled { get; private set; }

    private const double MinUiScale = 0.8;
    private const double MaxUiScale = 1.5;

    private static readonly (string Key, double BaseSize)[] ScalableFontSizes =
    {
        ("FontSize.CaptionSmall", 12),
        ("FontSize.Caption", 13),
        ("FontSize.Body", 14),
        ("FontSize.BodyStrong", 16),
        ("FontSize.Subtitle", 18),
        ("FontSize.Title", 20)
    };

    /// <summary>仅界面偏好（主题/语言/缩放）留在当前 Windows 用户下，不属于业务数据，不进入 DataRoot。</summary>
    private static string UiPrefsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OnlineTestSystem", "ui-prefs.txt");

    private static Dictionary<string, string> LoadUiPreferences()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(UiPrefsPath)) return values;
            string text = File.ReadAllText(UiPrefsPath).Trim();
            if (string.Equals(text, "dark", StringComparison.OrdinalIgnoreCase)
                || string.Equals(text, "light", StringComparison.OrdinalIgnoreCase))
            {
                values["theme"] = text.ToLowerInvariant();
                return values;
            }

            foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int separator = line.IndexOf('=');
                if (separator <= 0) continue;
                values[line[..separator].Trim()] = line[(separator + 1)..].Trim();
            }
        }
        catch { }
        return values;
    }

    private static void SaveUiPreferenceCore(string key, string value)
    {
        try
        {
            var values = LoadUiPreferences();
            values[key] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(UiPrefsPath)!);
            File.WriteAllLines(UiPrefsPath, values.Select(pair => $"{pair.Key}={pair.Value}"));
        }
        catch { }
    }

    public static string? LoadUiPreference(string key)
        => LoadUiPreferences().GetValueOrDefault(key);

    public static void SaveUiPreference(string key, string value) => SaveUiPreferenceCore(key, value);

    public static bool LoadDarkThemePreference()
        => string.Equals(LoadUiPreferences().GetValueOrDefault("theme"), "dark", StringComparison.OrdinalIgnoreCase);

    public static string? LoadLanguagePreference()
    {
        string? value = LoadUiPreferences().GetValueOrDefault("language");
        return value is "zh-CN" or "en-US" or "de-DE" ? value : null;
    }

    public static double LoadUiScalePreference()
    {
        string? text = LoadUiPreferences().GetValueOrDefault("scale");
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale)
            ? Math.Clamp(scale, MinUiScale, MaxUiScale)
            : 1.0;
    }

    /// <summary>新手引导是否已看过。原先跟着登录偏好文件存，去登录后并入统一的界面偏好。</summary>
    public static bool LoadHasSeenOnboarding()
        => string.Equals(LoadUiPreferences().GetValueOrDefault("onboarding.seen"), "1", StringComparison.Ordinal);

    public static void SaveHasSeenOnboarding(bool seen)
        => SaveUiPreference("onboarding.seen", seen ? "1" : "0");

    public static void ApplyUiScale(double scale, bool persist = true)
    {
        UiScale = Math.Round(Math.Clamp(scale, MinUiScale, MaxUiScale), 2);
        var resources = Current?.Resources;
        if (resources != null)
        {
            foreach (var (key, baseSize) in ScalableFontSizes)
                resources[key] = Math.Round(baseSize * UiScale, 1);
        }

        if (persist) SaveUiPreferenceCore("scale", UiScale.ToString("0.00", CultureInfo.InvariantCulture));
    }

    public static bool LoadResultSoundPreference()
    {
        string? value = LoadUiPreferences().GetValueOrDefault("sound");
        if (string.IsNullOrWhiteSpace(value)) return true;
        return !string.Equals(value, "0", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
    }

    public static void SetResultSoundEnabled(bool enabled, bool persist = true)
    {
        IsResultSoundEnabled = enabled;
        if (persist) SaveUiPreferenceCore("sound", enabled ? "1" : "0");
    }

    public static void PlayResultSound(bool isOk)
    {
        if (!IsResultSoundEnabled) return;
        try
        {
            if (isOk) System.Media.SystemSounds.Asterisk.Play();
            else System.Media.SystemSounds.Hand.Play();
        }
        catch { }
    }

    public static void ApplyTheme(bool isDark, bool persist = true)
    {
        IsDarkTheme = isDark;
        var dictUri = isDark
            ? new Uri("/OnlineTestSystem.Wpf;component/Resources/Theme.Dark.xaml", UriKind.Relative)
            : new Uri("/OnlineTestSystem.Wpf;component/Resources/Theme.xaml", UriKind.Relative);

        var dicts = Current?.Resources.MergedDictionaries;
        if (dicts != null)
        {
            // HandyControl 的皮肤决定了下拉弹层、滚动条等原生模板的明暗，
            // 只换本应用 Theme.xaml 会让 ComboBox 弹出层在深色下变成刺眼白块。
            var skinUri = new Uri(isDark
                ? "pack://application:,,,/HandyControl;component/Themes/SkinDark.xaml"
                : "pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml", UriKind.Absolute);
            for (int i = 0; i < dicts.Count; i++)
            {
                var src = dicts[i].Source?.OriginalString ?? string.Empty;
                if (src.Contains("HandyControl", StringComparison.OrdinalIgnoreCase)
                    && src.Contains("Skin", StringComparison.OrdinalIgnoreCase))
                {
                    dicts[i] = new ResourceDictionary { Source = skinUri };
                    break;
                }
            }

            int themeIndex = -1;
            for (int i = 0; i < dicts.Count; i++)
            {
                var src = dicts[i].Source?.OriginalString ?? string.Empty;
                if (src.Contains("Theme.", StringComparison.OrdinalIgnoreCase)
                    && !src.Contains("HandyControl", StringComparison.OrdinalIgnoreCase))
                {
                    themeIndex = i;
                    break;
                }
            }

            var newDict = new ResourceDictionary { Source = dictUri };
            if (themeIndex >= 0) dicts[themeIndex] = newDict;
            else dicts.Add(newDict);
        }

        if (persist) SaveUiPreferenceCore("theme", isDark ? "dark" : "light");

        // 资源字典替换会让 DynamicResource 自动更新；代码取色、转换器结果与自绘内容在这里补一次刷新。
        ThemeChanged?.Invoke(isDark);
        ThemeRefresh.RefreshAllWindows();
    }

    /// <summary>主题资源字典已替换后触发（即时换肤，无需重启）。</summary>
    public static event Action<bool>? ThemeChanged;

    /// <summary>语言字典已替换后触发，供各 VM 重算由 C# 拼接的文案。</summary>
    public static event Action<string>? LanguageChanged;

    public static void ApplyLanguage(string language, bool persist = true)
    {
        string normalized = language switch
        {
            "zh-CN" => "zh-CN",
            "en-US" => "en-US",
            "de-DE" => "de-DE",
            _ => "zh-CN"
        };

        var dictUri = normalized switch
        {
            "zh-CN" => new Uri("/OnlineTestSystem.Wpf;component/Resources/Strings.zh-CN.xaml", UriKind.Relative),
            "de-DE" => new Uri("/OnlineTestSystem.Wpf;component/Resources/Strings.de-DE.xaml", UriKind.Relative),
            _ => new Uri("/OnlineTestSystem.Wpf;component/Resources/Strings.en-US.xaml", UriKind.Relative)
        };

        var dicts = Current?.Resources.MergedDictionaries;
        if (dicts == null) return;

        // 不要按索引替换：索引 0 现在是 Theme.xaml，必须按 Source 找到语言字典。
        int langIndex = -1;
        for (int i = 0; i < dicts.Count; i++)
        {
            var src = dicts[i].Source?.OriginalString ?? string.Empty;
            if (src.Contains("Strings.", StringComparison.OrdinalIgnoreCase))
            {
                langIndex = i;
                break;
            }
        }

        var newDict = new ResourceDictionary { Source = dictUri };
        if (langIndex >= 0) dicts[langIndex] = newDict;
        else dicts.Add(newDict);

        if (persist) SaveUiPreferenceCore("language", normalized);

        // DataGridColumn 的表头绑定此代理，字典替换后主动通知一次
        LocalizedStrings.Instance.Refresh();

        LanguageChanged?.Invoke(normalized);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled UI exception");
            UiNotifier.ShowDialog(null, Loc.F("MsgUnexpectedError", "Unexpected error: {0}", args.Exception.Message), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled AppDomain exception");
            Log.CloseAndFlush();
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window w || w.WindowState != WindowState.Normal) return;

        var wa = SystemParameters.WorkArea;
        double maxW = Math.Max(360, wa.Width - 16);
        double maxH = Math.Max(240, wa.Height - 16);

        if (w.Width > maxW) w.Width = maxW;
        if (w.Height > maxH) w.Height = maxH;
        if (w.Left < wa.Left) w.Left = wa.Left;
        if (w.Top < wa.Top) w.Top = wa.Top;
        if (w.Left + w.Width > wa.Right) w.Left = Math.Max(wa.Left, wa.Right - w.Width);
        if (w.Top + w.Height > wa.Bottom) w.Top = Math.Max(wa.Top, wa.Bottom - w.Height);
    }

    /// <summary>
    /// 旧布局升级到统一 DataRoot 时的一次性复制迁移。
    /// 只在新库不存在且检测到旧库时执行；失败则阻止启动，避免在空库上继续产生新数据。
    /// </summary>
    private static async Task<bool> AdoptLegacyDataIfNeededAsync(IConfiguration config, StoragePaths storage)
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        bool adopt = !bool.TryParse(config["Storage:AdoptLegacyData"], out bool configured) || configured;
        if (!adopt)
        {
            if (LegacyDataAdoption.Detect(AppContext.BaseDirectory, localAppData) is { } skipped)
            {
                Log.Information(
                    "Legacy data detected (Layout={Layout}, Database={Database}) but Storage:AdoptLegacyData is disabled; skipped",
                    skipped.Layout, skipped.DatabasePath);
            }
            return true;
        }

        if (File.Exists(storage.DatabasePath)) return true;

        LegacyDataLocation? legacy = LegacyDataAdoption.Detect(AppContext.BaseDirectory, localAppData);
        if (legacy == null) return true;

        try
        {
            LegacyDataAdoptionResult result = await Task.Run(() => LegacyDataAdoption.Adopt(storage, legacy));
            if (!result.Adopted) return true;

            Log.Information(
                "Legacy data adopted: Layout={Layout}, Source={Source}, CopiedFiles={CopiedFiles}, Warnings={WarningCount}",
                legacy.Layout, legacy.DatabasePath, result.CopiedFiles, result.Warnings.Count);
            foreach (string warning in result.Warnings)
                Log.Warning("Legacy data adoption warning: {Warning}", warning);

            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgLegacyDataAdopted",
                    "Legacy data was copied to the new data root:\n{0}\n\nOriginal data remains unchanged at:\n{1}\n\nCopied files: {2}, warnings: {3}.",
                    storage.Root, legacy.LegacyRoot, result.CopiedFiles, result.Warnings.Count),
                Loc.T("TitleNotice", "Notice"),
                MessageBoxButton.OK,
                result.Warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Legacy data adoption failed");
            UiNotifier.ShowDialog(
                null,
                Loc.F("MsgLegacyDataAdoptionFailed",
                    "Copying legacy data to the new data root failed. The original data is unchanged.\n\n{0}",
                    ex.Message),
                Loc.T("TitleError", "Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>显示本机机器码（`--machine-code` 发证前查询用，在实例锁之前调用）。显示的是强化后的 V2 机器码。</summary>
    private static void ShowMachineCodeDialog()
    {
        MessageBox.Show(
            Loc.F("MsgMachineCodeOnly",
                "Machine code: {0}\n\nSend this code to the administrator to issue license.json.\n(Press Ctrl+C to copy this dialog.)",
                MachineCodeProvider.GetLocalMachineCodeV3()),
            Loc.T("TitleMachineBinding", "Machine Binding"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    /// <summary>
    /// 离线机器绑定校验：license.json 必须由配套私钥签发、机器码与本机一致（兼容 V1 旧证）、
    /// 未过期且未检测到有效期授权的时钟回拨。查找顺序：配置路径 → 程序目录 → 数据根目录。
    /// </summary>
    private bool EnforceMachineBinding(IConfiguration config, string dataRoot)
    {
        string machineCode = MachineCodeProvider.GetLocalMachineCodeV3();
        string configured = (config["MachineBinding:LicensePath"] ?? string.Empty).Trim();
        string licensePath = MachineBindingVerifier.ResolveLicensePath(configured, AppContext.BaseDirectory, dataRoot);
        IReadOnlyList<string> statePaths = MachineBindingVerifier.GetLicenseStatePaths(dataRoot);

        // 初始化运行时守卫：后续由主界面/引擎/放行/周期巡检重复执行同一套真实校验。
        LicenseGuard.Configure(new LicenseGuardOptions
        {
            LicensePath = licensePath,
            StatePaths = statePaths,
            UseRegistryState = true
        });
        MachineLicenseValidationResult result = LicenseGuard.Validate();
        if (result.IsValid)
        {
            Log.Information(
                "Machine binding valid: MachineCode={MachineCode} LicenseId={LicenseId} Holder={Holder} Expires={Expires} LicensePath={LicensePath} StateFiles={StateFiles}",
                machineCode,
                result.Payload?.LicenseId,
                result.Payload?.Holder,
                result.Payload?.ExpiresAt?.ToString("yyyy-MM-dd") ?? "never",
                licensePath,
                string.Join("; ", statePaths));
            return true;
        }

        Log.Warning(
            "Machine binding rejected: MachineCode={MachineCode} Reason={Reason} LicensePath={LicensePath} StatePaths={StatePaths} Detail={Detail}",
            machineCode, result.ReasonCode, licensePath, string.Join("; ", statePaths), result.Message);
        MessageBox.Show(
            Loc.F("MsgMachineBindingInvalid",
                "This program is bound to a specific computer and this computer failed license verification.\n\nMachine code: {0}\nReason: {1}\nLicense file: {2}\n\nRequest license.json with this machine code and place it next to the program or in the data directory (default %ProgramData%\\OnlineTestSystem).",
                machineCode,
                LicenseReasonText(result.ReasonCode),
                licensePath),
            Loc.T("TitleMachineBinding", "Machine Binding"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        Shutdown(2);
        return false;
    }

    /// <summary>
    /// 周期巡检授权（默认 300 秒，可用 appsettings.json 的 MachineBinding:RecheckSeconds 调整，范围 30~3600 秒）。
    /// 运行中授权被删除/替换/过期/篡改时钟状态时，下一次巡检即拒绝并退出。
    /// </summary>
    private void StartLicenseWatchdog(IConfiguration config)
    {
        int seconds = int.TryParse(config["MachineBinding:RecheckSeconds"], out int configured) && configured > 0
            ? configured
            : 300;
        seconds = Math.Clamp(seconds, 30, 3600);
        _licenseWatchdog = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(seconds)
        };
        _licenseWatchdog.Tick += (_, _) =>
        {
            if (Interlocked.Exchange(ref _licenseWatchdogBusy, 1) == 1) return;
            try
            {
                if (LicenseGuard.Check(out MachineLicenseValidationResult result)) return;
                HandleLicenseInvalidDuringRun(result);
            }
            finally
            {
                Interlocked.Exchange(ref _licenseWatchdogBusy, 0);
            }
        };
        _licenseWatchdog.Start();
        Log.Information("License watchdog started: RecheckSeconds={Seconds}", seconds);
    }

    /// <summary>
    /// 供关键操作（开始测试、导出/导入等）调用的授权闸门：未配置时放行（测试/工具），
    /// 已配置但校验失败时提示并请求退出，返回 false。
    /// </summary>
    public static bool EnsureLicenseValidForAction()
    {
        if (!LicenseGuard.IsConfigured) return true;
        if (LicenseGuard.Check(out MachineLicenseValidationResult result)) return true;
        HandleLicenseInvalidDuringRun(result);
        return false;
    }

    private static void HandleLicenseInvalidDuringRun(MachineLicenseValidationResult result)
    {
        Log.Warning(
            "License runtime check failed: Reason={Reason} Detail={Detail}",
            result.ReasonCode, result.Message);
        Application? app = Current;
        if (app == null) return;
        if (Interlocked.Exchange(ref _licenseFailureHandled, 1) == 1) return;

        void Fail()
        {
            try
            {
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                MessageBox.Show(
                    Loc.F("MsgMachineBindingLost",
                        "License verification failed during operation.\n\nReason: {0}\n\nPlease contact the administrator and restart the program.",
                        LicenseReasonText(result.ReasonCode)),
                    Loc.T("TitleMachineBinding", "Machine Binding"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                app.Shutdown(2);
            }
        }

        if (app.Dispatcher.CheckAccess()) Fail();
        else app.Dispatcher.BeginInvoke(Fail);
    }

    private static string LicenseReasonText(string reasonCode) => reasonCode switch
    {
        MachineLicenseValidationResult.Missing => Loc.T("LicReasonMissing", "License file license.json was not found"),
        MachineLicenseValidationResult.Malformed => Loc.T("LicReasonMalformed", "License file is malformed or unreadable"),
        MachineLicenseValidationResult.InvalidSignature => Loc.T("LicReasonInvalidSignature", "License signature is invalid"),
        MachineLicenseValidationResult.MachineMismatch => Loc.T("LicReasonMachineMismatch", "License belongs to another computer"),
        MachineLicenseValidationResult.Expired => Loc.T("LicReasonExpired", "License has expired"),
        MachineLicenseValidationResult.ClockRollback => Loc.T("LicReasonClockRollback",
            "The system date is earlier than the last recorded run date; the expiring license was rejected. Correct the system clock and retry"),
        MachineLicenseValidationResult.StateTampered => Loc.T("LicReasonStateTampered",
            "License clock state is corrupted or tampered with; the expiring license was rejected"),
        MachineLicenseValidationResult.UnsupportedVersion => Loc.T("LicReasonUnsupportedVersion", "License version is not supported"),
        _ => reasonCode
    };

    /// <summary>
    /// 待机监控轮询周期（appsettings.json 的 Monitor 段，均为可选）。
    /// 非法/越界值由 <see cref="MonitorPollingOptions.Normalized"/> 按安全范围钳制：
    /// 断电复位与 Unsafe 周期绝不允许超过 250ms，环境刷新不超过质量监视器过期阈值。
    /// </summary>
    private static MonitorPollingOptions ReadMonitorPollingOptions(IConfiguration config)
    {
        MonitorPollingOptions defaults = MonitorPollingOptions.Default;
        int Read(string key, int fallback)
            => int.TryParse(config[key], out int value) && value > 0 ? value : fallback;

        return new MonitorPollingOptions
        {
            StandbyIntervalMs = Read("Monitor:StandbyIntervalMs", defaults.StandbyIntervalMs),
            WaitingPowerOnIntervalMs = Read("Monitor:WaitingPowerOnIntervalMs", defaults.WaitingPowerOnIntervalMs),
            PowerOffResetIntervalMs = Read("Monitor:PowerOffResetIntervalMs", defaults.PowerOffResetIntervalMs),
            SafetyIntervalMs = Read("Monitor:SafetyIntervalMs", defaults.SafetyIntervalMs),
            EnvironmentRefreshMs = Read("Monitor:EnvironmentRefreshMs", defaults.EnvironmentRefreshMs),
            DisplayIntervalMs = Read("Monitor:DisplayIntervalMs", defaults.DisplayIntervalMs),
            FailureInitialBackoffMs = Read("Monitor:FailureInitialBackoffMs", defaults.FailureInitialBackoffMs),
            FailureMaxBackoffMs = Read("Monitor:FailureMaxBackoffMs", defaults.FailureMaxBackoffMs),
            ErrorLogRepeatWindowMs = Read("Monitor:ErrorLogRepeatWindowMs", defaults.ErrorLogRepeatWindowMs)
        }.Normalized();
    }

    /// <summary>
    /// 生产磁盘安全阈值：低于该值时禁止开测。默认 1 GB；配置为 0 可关闭拦截（不建议）。
    /// </summary>
    private static long ReadMinimumFreeDiskSpaceBytes(IConfiguration config)
    {
        if (long.TryParse(config["Storage:MinFreeDiskSpaceMb"], out long megabytes) && megabytes >= 0)
            return megabytes * 1024L * 1024;
        return DiskSpaceGuard.DefaultMinimumFreeBytes;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _licenseWatchdog?.Stop(); _licenseWatchdog = null; } catch { }
        try { _backfillCts?.Cancel(); } catch { }
        var lifetime = Services?.GetService<ApplicationLifetimeService>();
        if (lifetime is { IsPrepared: false })
            Log.Error("Application exited without prepared lifecycle shutdown. Startup or forced-exit path may have skipped cleanup.");

        // 释放数据根目录实例锁，避免下次启动误判「已在运行」。
        _instanceLock?.Dispose();
        _instanceLock = null;

        Log.CloseAndFlush();
        base.OnExit(e);
    }
}

