using System.IO;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 所有窗口统一按工作区钳制：1366×768 / 125% 缩放下也不会超出屏幕或被裁切。
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded));

        _instanceMutex = new Mutex(true, @"Local\OnlineTestSystem_Wpf_SingleInstance", out bool createdNew);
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

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(logDir, "app-.log"), rollingInterval: RollingInterval.Day)
            .CreateLogger();

        RegisterGlobalExceptionHandlers();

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

            var mainVm = Services.GetRequiredService<MainViewModel>();
            await mainVm.InitializeAsync((text, progress) => splash.SetStatus(text, progress));

            splash.SetStatus(Loc.T("SplashReady", "Ready"), 1.0);
            ApplyTheme(LoadDarkThemePreference(), persist: false);
            ApplyLanguage(mainVm.RuntimeSettings.Language);

            var mainWindow = new MainWindow(mainVm, Services);
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();
            splash.Close();
        }
        catch (Exception ex)
        {
            splash.Close();
            Log.Fatal(ex, "Application startup failed");
            UiNotifier.ShowDialog(null, Loc.F("MsgStartupFailed", "Startup failed: {0}", ex.Message), Loc.T("TitleError", "Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(-1);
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

    public static void ApplyLanguage(string language)
    {
        var dictUri = language == "zh-CN"
            ? new Uri("Resources/Strings.zh-CN.xaml", UriKind.Relative)
            : new Uri("Resources/Strings.en-US.xaml", UriKind.Relative);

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

