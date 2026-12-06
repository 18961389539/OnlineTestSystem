using System.Diagnostics;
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
    public IServiceProvider Services { get; private set; } = null!;

    /// <summary>导出文件的可写目录。安装目录只读时自动回退到 LocalAppData（与 DB/日志同策略）。</summary>
    public static string ExportDirectory { get; private set; } = string.Empty;

    /// <summary>日志目录，供运维页查看日志与打包诊断。</summary>
    public static string LogDirectory { get; private set; } = string.Empty;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 所有窗口统一按工作区钳制：1366×768 / 125% 缩放下也不会超出屏幕或被裁切。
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

        bool baseWritable = IsDirectoryWritable(AppContext.BaseDirectory);
        string logDir = ResolveWritablePath(config["Logging:LogDirectory"], "Logs", baseWritable);
        Directory.CreateDirectory(logDir);
        LogDirectory = logDir;

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(logDir, "app-.log"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        RegisterGlobalExceptionHandlers();

        // 主题只依赖本地偏好，必须在创建任何窗口和 MainViewModel 之前应用：
        // 否则 MainViewModel 会先缓存默认浅色，顶栏主题按钮随后只能切到深色、无法切回。
        ApplyTheme(LoadDarkThemePreference(), persist: false);

        string dbPath = ResolveWritablePath(config["Database:SqlitePath"], Path.Combine("Data", "OnlineTest.db"), baseWritable);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        // 导出目录与 DB/日志同策略：安装目录可写就放安装目录，否则回退 LocalAppData。
        ExportDirectory = ResolveWritablePath(config["Export:Directory"], "Exports", baseWritable);
        Directory.CreateDirectory(ExportDirectory);
        Log.Information("Export directory: {ExportDirectory}", ExportDirectory);

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(opt => opt.UseSqlite($"Data Source={dbPath}"));
        services.AddSingleton<OnlineTestRepository>();
        services.AddSingleton<LegacyImporter>();
        services.AddSingleton<ExcelReportExporter>();
        services.AddSingleton<TestReportDataBuilder>();
        services.AddSingleton<PdfReportGenerator>();
        services.AddSingleton<LabelPrintService>();
        services.AddSingleton<ConfigPackageService>();
        services.AddSingleton<DatabaseBackupService>();
        services.AddSingleton<DatabaseRestoreService>();
        services.AddSingleton<PendingTestRecordStore>();
        services.AddSingleton<DiagnosticsExporter>();
        services.AddSingleton<DeviceHealthMonitor>();
        services.AddSingleton<QualityStatisticsService>();
        services.AddSingleton<QualityInsightService>();
        services.AddSingleton<QualityAlertService>();
        services.AddSingleton<QualityAdvancedAnalysisService>();
        services.AddSingleton(new AuditAnchorStore(Path.Combine(ExportDirectory, "AuditAnchors", "audit-anchor.json")));
        services.AddSingleton<AuditService>();
        services.AddSingleton<AuditIntegrityService>();
        services.AddSingleton<UserAccountService>();
        services.AddSingleton<SessionService>();
        services.AddSingleton<AuditLogger>();
        services.AddSingleton<HardwareManager>();
        services.AddSingleton(sp =>
        {
            var hw = sp.GetRequiredService<HardwareManager>();
            return new TestEngine(hw.IO, hw.Pressure, hw.Electric, hw.TempHumi)
            {
                // Core 不引用 WPF 资源；按 key 动态查当前语言字典，切换语言后立即生效。
                Localize = key => Current?.TryFindResource(key) as string
            };
        });

        services.AddSingleton<MainViewModel>();
        services.AddTransient<ModelSettingsViewModel>();
        services.AddTransient<CalibrationViewModel>();
        services.AddTransient<HistoryQueryViewModel>();
        services.AddTransient<DeviceDebugViewModel>();
        services.AddSingleton<DeviceOpsViewModel>();
        services.AddSingleton<QualityStatsViewModel>();
        services.AddSingleton<UsersAuditViewModel>();

        Services = services.BuildServiceProvider();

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
                await DatabaseInitializer.InitializeAsync(db);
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

            splash.Close();

            var accounts = Services.GetRequiredService<UserAccountService>();
            bool autoLogin = !bool.TryParse(config["Security:AutoLoginAsAdmin"], out bool configuredAutoLogin)
                             || configuredAutoLogin;

            if (autoLogin)
            {
                // 默认以完整权限（管理员）直接进入，便于产线调试/演示；
                // 需要恢复账号登录时，把 appsettings.json 的 Security:AutoLoginAsAdmin 设为 false。
                await SignInWithFullAccessAsync(accounts, session);
            }
            else
            {
                // 启动即要求账号登录：没有登录就没有可追溯的操作者
                var login = new LoginWindow(accounts, session)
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

            var mainWindow = new MainWindow(mainVm, Services);
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();

            // 设备健康监控与启动备份：都不阻塞主界面
            Services.GetRequiredService<DeviceHealthMonitor>().Start();
            _ = RunStartupMaintenanceAsync(mainVm.RuntimeSettings);
        }
        catch (Exception ex)
        {
            splash.Close();
            Log.Fatal(ex, "Application startup failed");
            UiNotifier.ShowDialog(null, Loc.F("MsgStartupFailed", "Startup failed: {0}", ex.Message), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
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

    /// <summary>启动维护：距上次备份超过 24 小时就自动备份一次。失败只记日志，不影响启动。</summary>
    private async Task RunStartupMaintenanceAsync(Core.Models.AppRuntimeSettings settings)
    {
        try
        {
            if (settings.AuditRetentionDays > 0)
            {
                var audit = Services.GetRequiredService<AuditService>();
                int removed = await audit.PruneAsync(settings.AuditRetentionDays);
                if (removed > 0)
                    Log.Information("Audit retention removed {Count} record(s) older than {Days} day(s)",
                        removed, settings.AuditRetentionDays);
            }

            if (!settings.AutoBackup) return;

            var backup = Services.GetRequiredService<DatabaseBackupService>();
            string dir = Path.Combine(ExportDirectory, "Backup");
            string? path = await backup.AutoBackupIfDueAsync(dir, settings.BackupRetention, TimeSpan.FromHours(24));

            if (path != null)
                Log.Information("Startup database backup created: {Path}", path);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Startup database backup failed");
        }
    }

    public static bool IsDarkTheme { get; private set; }

    private static string UiPrefsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OnlineTestSystem", "ui-prefs.txt");

    public static bool LoadDarkThemePreference()
    {
        try
        {
            return File.Exists(UiPrefsPath)
                && string.Equals(File.ReadAllText(UiPrefsPath).Trim(), "dark", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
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

        if (persist)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(UiPrefsPath)!);
                File.WriteAllText(UiPrefsPath, isDark ? "dark" : "light");
            }
            catch { }
        }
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
        try
        {
            if (_ownsMutex)
            {
                try { _instanceMutex?.ReleaseMutex(); } catch { }
                _ownsMutex = false;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                Shutdown(0);
                return;
            }

            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory
            });

            Shutdown(0);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Restart for theme change failed");
        }
    }

    public static void ApplyLanguage(string language)
    {
        var dictUri = language switch
        {
            "zh-CN" => new Uri("Resources/Strings.zh-CN.xaml", UriKind.Relative),
            "de-DE" => new Uri("Resources/Strings.de-DE.xaml", UriKind.Relative),
            _ => new Uri("Resources/Strings.en-US.xaml", UriKind.Relative)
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

        // DataGridColumn 的表头绑定此代理，字典替换后主动通知一次
        LocalizedStrings.Instance.Refresh();

        LanguageChanged?.Invoke(language);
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

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            var engine = Services?.GetService<TestEngine>();
            if (engine != null) await engine.StopMonitorAsync();

            var healthMonitor = Services?.GetService<DeviceHealthMonitor>();
            if (healthMonitor != null) await healthMonitor.DisposeAsync();

            var hw = Services?.GetService<HardwareManager>();
            if (hw != null)
            {
                if (hw.IO.IsConnected)
                {
                    try { await hw.IO.SetAllOffAsync(); } catch { }
                }
                await hw.DisposeAsync();
            }
        }
        catch { }
        if (_ownsMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
        }
        _instanceMutex?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}

