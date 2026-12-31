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
using OnlineTestSystem.Wpf.Services;
using OnlineTestSystem.Wpf.ViewModels;
using OnlineTestSystem.Wpf.Views;
using Serilog;

namespace OnlineTestSystem.Wpf;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private bool _restartRequested;
    private CancellationTokenSource? _backfillCts;
    public IServiceProvider Services { get; private set; } = null!;

    /// <summary>导出文件的可写目录。安装目录只读时自动回退到 LocalAppData（与 DB/日志同策略）。</summary>
    public static string ExportDirectory { get; private set; } = string.Empty;

    /// <summary>日志目录，供运维页查看日志与打包诊断。</summary>
    public static string LogDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// 是否在登录时强制修改默认口令/重置口令。默认 false：
    /// 生产现场不拦登录，系统设置页仍可主动修改密码。
    /// </summary>
    public static bool ForcePasswordChangeOnLogin { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 所有窗口统一按工作区钳制：1366×768 / 150% 缩放下也不会超出屏幕或被裁切。
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded));

        _instanceMutex = new Mutex(true, @"Local\OnlineTestSystem_Wpf_SingleInstance", out bool createdNew);
        // 主题切换会以"重启"方式生效，旧实例可能还差几百毫秒才退出，这里给它一点时间。
        for (int i = 0; i < 40 && !createdNew; i++)
        {
            Thread.Sleep(100);
            _instanceMutex.Dispose();
            _instanceMutex = new Mutex(true, @"Local\OnlineTestSystem_Wpf_SingleInstance", out createdNew);
        }

        _ownsMutex = createdNew;
        if (!createdNew)
        {
            UiNotifier.ShowDialog(null, Loc.T("MsgAlreadyRunning", "Online Test System is already running."), Loc.T("TitleNotice", "Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .Build();

        // 缺键、写错、拼错一律按 false 处理：生产现场默认不强制改密。
        ForcePasswordChangeOnLogin =
            bool.TryParse(config["Security:ForcePasswordChangeOnLogin"], out bool forceChange) && forceChange;

        bool baseWritable = IsDirectoryWritable(AppContext.BaseDirectory);
        string logDir = ResolveWritablePath(config["Logging:LogDirectory"], "Logs", baseWritable);
        Directory.CreateDirectory(logDir);
        LogDirectory = logDir;

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(logDir, "app-.log"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        Log.Information(
            "Security:ForcePasswordChangeOnLogin={ForcePasswordChange}",
            ForcePasswordChangeOnLogin);

        RegisterGlobalExceptionHandlers();

        // 主题、字号缩放、语言与提示音只依赖本地偏好，必须在创建任何窗口和 MainViewModel 之前应用：
        // 否则 MainViewModel 会先缓存默认浅色，顶栏主题按钮随后只能切到深色、无法切回；
        // 且闪屏首帧也能立即呈现用户的界面语言，避免英文/德文环境先闪一轮中文。
        ApplyTheme(LoadDarkThemePreference(), persist: false);
        ApplyUiScale(LoadUiScalePreference(), persist: false);
        var savedLanguage = LoadLanguagePreference();
        if (!string.IsNullOrWhiteSpace(savedLanguage))
            ApplyLanguage(savedLanguage, persist: false);
        IsResultSoundEnabled = LoadResultSoundPreference();

        // 机器绑定：在创建数据库/硬件/主界面前完成离线签名授权校验；未授权直接退出。
        if (!EnforceMachineBinding(config, e.Args)) return;

        string dbPath = ResolveWritablePath(config["Database:SqlitePath"], Path.Combine("Data", "OnlineTest.db"), baseWritable);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        // 导出目录与 DB/日志同策略：安装目录可写就放安装目录，否则回退 LocalAppData。
        ExportDirectory = ResolveWritablePath(config["Export:Directory"], "Exports", baseWritable);
        Directory.CreateDirectory(ExportDirectory);
        Log.Information("Export directory: {ExportDirectory}", ExportDirectory);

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
            sp.GetRequiredService<OnlineTestRepository>()));
        services.AddSingleton<DatabaseRestoreService>();
        services.AddSingleton<PendingResultStore>();
        // 兼容旧入口：容器内两者指向同一个实例，避免两套待补存目录/两个重放器。
        services.AddSingleton<PendingTestRecordStore>(sp => sp.GetRequiredService<PendingResultStore>());
        services.AddSingleton<TestRunJournal>();
        services.AddSingleton(_ => new OnlineTestSystem.Core.Services.TestRunArchiveStore());
        services.AddSingleton(_ => new RawDataSpoolStore());
        services.AddSingleton<ResultRecoveryService>();
        services.AddSingleton(sp => new DiskSpaceGuard(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<PendingResultStore>(),
            ReadMinimumFreeDiskSpaceBytes(config)));
        services.AddSingleton<StartupRecoveryService>();
        services.AddSingleton(sp => new DatabaseArchiveService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<DatabaseBackupService>(),
            Path.Combine(ExportDirectory, "Archive")));
        services.AddSingleton<DatabaseIntegrityService>();
        services.AddSingleton(_ => new MaintenanceStateStore(
            Path.Combine(ExportDirectory, "MaintenanceState.json")));
        services.AddSingleton<DiagnosticsExporter>();
        services.AddSingleton<DeviceHealthMonitor>();
        services.AddSingleton<QualityStatisticsService>();
        services.AddSingleton<DemoDataService>();
        services.AddSingleton<DeviceEventArchiveService>();
        services.AddSingleton<QualityInsightService>();
        services.AddSingleton<QualityAlertService>();
        services.AddSingleton<QualityAdvancedAnalysisService>();
        services.AddSingleton<QualitySpcService>();
        services.AddSingleton(new AuditAnchorStore(Path.Combine(ExportDirectory, "AuditAnchors", "audit-anchor.json")));
        services.AddSingleton<AuditService>();
        services.AddSingleton<AuditIntegrityService>();
        services.AddSingleton<ModelReferenceDataService>();
        services.AddSingleton<RecipeFileService>();
        services.AddSingleton<RecipeCraftCardGenerator>();
        services.AddSingleton(sp => new UserAccountService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<AuditService>(),
            enforcePasswordChange: ForcePasswordChangeOnLogin));
        services.AddSingleton<SessionService>();
        services.AddSingleton<AuditLogger>();
        services.AddSingleton(_ => new HardwareManager
        {
            // 与 TestEngine 同机制：按 key 动态查当前语言字典，连接错误提示随界面语言切换。
            Localize = key => Current?.TryFindResource(key) as string
        });
        services.AddSingleton(sp =>
        {
            var hw = sp.GetRequiredService<HardwareManager>();
            return new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi, hw.PowerSupply, hw.AcPowerSource)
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
        services.AddSingleton<UsersAuditViewModel>();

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
            var factory = Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.InitializeAsync(
                    db,
                    enforcePasswordChange: ForcePasswordChangeOnLogin);
            }

            // 升级前没有链哈希的旧审计在这里一次补齐，后续写入才能继续串链。
            await Services.GetRequiredService<AuditService>().EnsureChainAsync();

            var mainVm = Services.GetRequiredService<MainViewModel>();
            await mainVm.InitializeAsync((text, progress) => splash.SetStatus(text, progress));

            splash.SetStatus(Loc.T("SplashReady", "Ready"), 1.0);
            ApplyLanguage(mainVm.RuntimeSettings.Language);
            // 初始化期间还是默认语言字典，C# 拼接的文案需要按实际语言再刷一遍；
            // 此时主窗口尚未创建，不能依赖 LanguageChanged 的窗口订阅。
            mainVm.RefreshLocalizedText(mainVm.RuntimeSettings.Language);

            var session = Services.GetRequiredService<SessionService>();
            session.TimeoutMinutes = mainVm.RuntimeSettings.SessionTimeoutMinutes;

            // 历史索引回填移到后台：启动阶段只建结构/恢复检查，不再同步扫历史表；
            // 回填期间未完成时仓储历史筛选自动走兼容路径，保证结果正确。
            _backfillCts = new CancellationTokenSource();
            StartHistoryIndexBackfill(Services, _backfillCts.Token);

            splash.Close();

            var accounts = Services.GetRequiredService<UserAccountService>();

            // fail-closed：键缺失、JSON 拼错、值写成 "yes"，一律按 false 处理并强制登录。
            // 以前是 `!TryParse(...) || configured`，等于「配置读不出来就免登录直进管理员」，
            // 配置损坏或现场手改出错都会静默丢失权限隔离。
            bool autoLogin = false;
            if (bool.TryParse(config["Security:AutoLoginAsAdmin"], out bool configuredAutoLogin))
            {
                autoLogin = configuredAutoLogin;
            }
            else
            {
                Log.Warning("Security:AutoLoginAsAdmin missing or unparsable; account sign-in is enforced");
            }

            if (autoLogin)
            {
                // 仅本地开发/演示用：以完整权限直接进入。产线配置必须保持 false，
                // 否则审计记录的操作者归属会统一变成同一个"管理员"。
                Log.Warning("AutoLoginAsAdmin is enabled: account sign-in is bypassed");
                await SignInWithFullAccessAsync(accounts, session);
            }
            else
            {
                // 启动即要求账号登录：没有登录就没有可追溯的操作者
                var login = new LoginWindow(
                    accounts,
                    session,
                    enforcePasswordChange: ForcePasswordChangeOnLogin)
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };

                if (login.ShowDialog() != true || !login.IsAuthenticated)
                {
                    Log.Information("Sign-in cancelled, application shuts down");
                    Shutdown(0);
                    return;
                }
            }

            var mainWindow = new MainWindow(mainVm, new ServiceProviderViewFactory(Services));
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();

            // 设备健康监控与后台维护：都不阻塞主界面
            Services.GetRequiredService<DeviceHealthMonitor>().Start();
            Services.GetRequiredService<DatabaseMaintenanceService>().Start();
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
    /// 免登录完整权限模式：优先使用库里的启用管理员；库里没有可用账号时用内置管理员身份。
    /// 会话空闲锁定同时关闭，否则长时间不操作仍会弹登录。
    /// </summary>
    private async Task SignInWithFullAccessAsync(UserAccountService accounts, SessionService session)
    {
        AppUser? user;
        try
        {
            var users = await accounts.ListUsersAsync();
            user = users.FirstOrDefault(x => x.IsActive && x.Role == UserRole.Administrator
                                             && string.Equals(x.UserName, "admin", StringComparison.OrdinalIgnoreCase))
                   ?? users.FirstOrDefault(x => x.IsActive && x.Role == UserRole.Administrator);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Auto sign-in could not read accounts; using built-in administrator");
            user = null;
        }

        user ??= new AppUser
        {
            UserName = "admin",
            DisplayName = "Administrator",
            Role = UserRole.Administrator,
            IsActive = true
        };

        session.SignIn(user);
        session.TimeoutMinutes = 0;
        Log.Information("Auto sign-in as {User} ({Role})", user.UserName, user.Role);

        try
        {
            await Services.GetRequiredService<AuditLogger>().LogAsync(
                AuditActions.Login, "session", detail: "auto sign-in (full access)");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Auto sign-in audit failed");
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
    }

    /// <summary>语言字典已替换后触发，供各 VM 重算由 C# 拼接的文案。</summary>
    public static event Action<string>? LanguageChanged;

    /// <summary>
    /// 重启自身。HandyControl 的控件模板在首次解析时就固化了画笔，
    /// 运行时换肤只会让自家样式生效、按钮/下拉框仍是旧色，
    /// 因此主题切换以重启方式落地（DB 与日志都已在文件里，不会丢数据）。
    /// </summary>
    public void RequestRestart()
    {
        _restartRequested = true;
        Shutdown(0);
    }

    public void CancelRestartRequest() => _restartRequested = false;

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

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".write_probe_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveWritablePath(string? configured, string defaultRelative, bool baseWritable)
    {
        string target = string.IsNullOrWhiteSpace(configured) ? defaultRelative : configured.Trim();
        if (Path.IsPathRooted(target)) return target;
        if (baseWritable) return Path.Combine(AppContext.BaseDirectory, target);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OnlineTestSystem", target);
    }

    /// <summary>
    /// 离线机器绑定校验：license.json 必须由配套私钥签发、机器码与本机一致且未过期。
    /// 支持命令行 `--machine-code` 仅显示本机机器码（便于给管理员发证）。
    /// </summary>
    private bool EnforceMachineBinding(IConfiguration config, string[] args)
    {
        string machineCode = MachineCodeProvider.GetLocalMachineCode();
        if (args.Any(a => string.Equals(a, "--machine-code", StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(
                Loc.F("MsgMachineCodeOnly",
                    "Machine code: {0}\n\nSend this code to the administrator to issue license.json.\n(Press Ctrl+C to copy this dialog.)",
                    machineCode),
                Loc.T("TitleMachineBinding", "Machine Binding"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return false;
        }

        string configured = (config["MachineBinding:LicensePath"] ?? string.Empty).Trim();
        if (configured.Length == 0) configured = MachineBindingVerifier.DefaultLicenseFileName;
        string licensePath = Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(AppContext.BaseDirectory, configured);

        MachineLicenseValidationResult result = MachineBindingVerifier.VerifyFile(licensePath, machineCode);
        if (result.IsValid)
        {
            Log.Information(
                "Machine binding valid: MachineCode={MachineCode} LicenseId={LicenseId} Holder={Holder} Expires={Expires}",
                machineCode,
                result.Payload?.LicenseId,
                result.Payload?.Holder,
                result.Payload?.ExpiresAt?.ToString("yyyy-MM-dd") ?? "never");
            return true;
        }

        Log.Warning(
            "Machine binding rejected: MachineCode={MachineCode} Reason={Reason} LicensePath={LicensePath} Detail={Detail}",
            machineCode, result.ReasonCode, licensePath, result.Message);
        MessageBox.Show(
            Loc.F("MsgMachineBindingInvalid",
                "This program is bound to a specific computer and this computer failed license verification.\n\nMachine code: {0}\nReason: {1}\nLicense file: {2}\n\nSend the machine code to the administrator to issue license.json and place it next to the program.",
                machineCode,
                LicenseReasonText(result.ReasonCode),
                licensePath),
            Loc.T("TitleMachineBinding", "Machine Binding"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        Shutdown(2);
        return false;
    }

    private static string LicenseReasonText(string reasonCode) => reasonCode switch
    {
        MachineLicenseValidationResult.Missing => Loc.T("LicReasonMissing", "License file license.json was not found"),
        MachineLicenseValidationResult.Malformed => Loc.T("LicReasonMalformed", "License file is malformed or unreadable"),
        MachineLicenseValidationResult.InvalidSignature => Loc.T("LicReasonInvalidSignature", "License signature is invalid"),
        MachineLicenseValidationResult.MachineMismatch => Loc.T("LicReasonMachineMismatch", "License belongs to another computer"),
        MachineLicenseValidationResult.Expired => Loc.T("LicReasonExpired", "License has expired"),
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
        try { _backfillCts?.Cancel(); } catch { }
        var lifetime = Services?.GetService<ApplicationLifetimeService>();
        if (lifetime is { IsPrepared: false })
            Log.Error("Application exited without prepared lifecycle shutdown. Startup or forced-exit path may have skipped cleanup.");

        if (_ownsMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
        }
        _instanceMutex?.Dispose();

        if (_restartRequested)
        {
            try
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe))
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = AppContext.BaseDirectory
                    });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Restart after prepared shutdown failed");
            }
        }

        Log.CloseAndFlush();
        base.OnExit(e);
    }
}

