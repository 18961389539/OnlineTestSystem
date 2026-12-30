using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 界面层按需取用的服务与 ViewModel。
///
/// 以前 <c>MainWindow</c> 直接持有 <see cref="IServiceProvider"/>，在 1116 行里散着 16 处
/// <c>GetService&lt;T&gt;()</c>：哪些依赖真正存在、哪些可空、哪几个是 Transient，
/// 只能靠通读代码才能知道，也无法用假实现替换其中任何一个。
///
/// 这层把「解析」收敛成一组有名字的强类型成员：依赖关系一眼可见，
/// MainWindow 只依赖接口，测试可以用假实现替换而不必搭一个完整容器。
/// 注意这里**不做缓存**，与原来的每次解析语义完全一致（ViewModel 的生命周期仍由 DI 决定）。
/// </summary>
public interface IViewFactory
{
    /// <summary>未注册时为 null：界面退化成「不鉴权、不写审计」的调试形态。</summary>
    SessionService? Session { get; }

    /// <summary>容器里注册了 <see cref="SessionService"/> 才启用登录/权限门禁。</summary>
    bool AuthEnabled { get; }

    AuditLogger? Audit { get; }

    ApplicationLifetimeService? Lifetime { get; }

    LoginPreferencesService? Preferences { get; }

    /// <summary>未注册账号服务时为 null（界面会退化成不需要登录的调试形态）。</summary>
    UserAccountService? Accounts { get; }

    /// <summary>未注册时回落到新建实例：打印功能不应因为容器没配就整块不可用。</summary>
    LabelPrintService LabelPrinter { get; }

    OnlineTestRepository Repository { get; }

    TestReportDataBuilder? ReportBuilder { get; }

    HistoryQueryViewModel History { get; }

    CalibrationViewModel Calibration { get; }

    DeviceDebugViewModel DeviceDebug { get; }

    DeviceOpsViewModel DeviceOps { get; }

    DatabaseMaintenanceViewModel DatabaseMaintenance { get; }

    QualityStatsViewModel QualityStats { get; }

    UsersAuditViewModel UsersAudit { get; }

    ModelSettingsViewModel ModelSettings { get; }

    SystemSettingsViewModel SystemSettings { get; }
}

/// <summary>基于 DI 容器的实现。生命周期全部交给容器，这里只做转发。</summary>
public sealed class ServiceProviderViewFactory(IServiceProvider services) : IViewFactory
{
    // 会话只解析一次：AuthEnabled 与 Preferences 都要看它是否注册，
    // 两次 GetService 在将来把 SessionService 改成 Transient 时会得出不同结论。
    private SessionService? _session;
    private bool _sessionResolved;

    public SessionService? Session
    {
        get
        {
            if (!_sessionResolved)
            {
                _session = services.GetService(typeof(SessionService)) as SessionService;
                _sessionResolved = true;
            }
            return _session;
        }
    }

    public bool AuthEnabled => Session != null;

    public AuditLogger? Audit => services.GetService(typeof(AuditLogger)) as AuditLogger;

    public ApplicationLifetimeService? Lifetime =>
        services.GetService(typeof(ApplicationLifetimeService)) as ApplicationLifetimeService;

    public LoginPreferencesService? Preferences =>
        services.GetService(typeof(LoginPreferencesService)) as LoginPreferencesService
        ?? (AuthEnabled ? new LoginPreferencesService() : null);

    public UserAccountService? Accounts => services.GetService(typeof(UserAccountService)) as UserAccountService;

    public LabelPrintService LabelPrinter =>
        services.GetService(typeof(LabelPrintService)) as LabelPrintService ?? new LabelPrintService();

    public OnlineTestRepository Repository =>
        services.GetRequiredService<OnlineTestRepository>();

    public TestReportDataBuilder? ReportBuilder =>
        services.GetService(typeof(TestReportDataBuilder)) as TestReportDataBuilder;

    public HistoryQueryViewModel History =>
        services.GetRequiredService<HistoryQueryViewModel>();

    public CalibrationViewModel Calibration =>
        services.GetRequiredService<CalibrationViewModel>();

    public DeviceDebugViewModel DeviceDebug =>
        services.GetRequiredService<DeviceDebugViewModel>();

    public DeviceOpsViewModel DeviceOps =>
        services.GetRequiredService<DeviceOpsViewModel>();

    public DatabaseMaintenanceViewModel DatabaseMaintenance =>
        services.GetRequiredService<DatabaseMaintenanceViewModel>();

    public QualityStatsViewModel QualityStats =>
        services.GetRequiredService<QualityStatsViewModel>();

    public UsersAuditViewModel UsersAudit =>
        services.GetRequiredService<UsersAuditViewModel>();

    public ModelSettingsViewModel ModelSettings =>
        services.GetRequiredService<ModelSettingsViewModel>();

    public SystemSettingsViewModel SystemSettings =>
        services.GetRequiredService<SystemSettingsViewModel>();
}
