using Microsoft.Extensions.DependencyInjection;
using OnlineTestSystem.Data.Services;
using OnlineTestSystem.Wpf.ViewModels;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 界面层按需取用的服务与 ViewModel。
///
/// 这层把「解析」收敛成一组有名字的强类型成员：依赖关系一眼可见，
/// MainWindow 只依赖接口，测试可以用假实现替换而不必搭一个完整容器。
/// 注意这里**不做缓存**，与原来的每次解析语义完全一致（ViewModel 的生命周期仍由 DI 决定）。
/// </summary>
public interface IViewFactory
{
    AuditLogger? Audit { get; }

    ApplicationLifetimeService? Lifetime { get; }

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

    ModelSettingsViewModel ModelSettings { get; }

    SystemSettingsViewModel SystemSettings { get; }
}

/// <summary>基于 DI 容器的实现。生命周期全部交给容器，这里只做转发。</summary>
public sealed class ServiceProviderViewFactory(IServiceProvider services) : IViewFactory
{
    public AuditLogger? Audit => services.GetService(typeof(AuditLogger)) as AuditLogger;

    public ApplicationLifetimeService? Lifetime =>
        services.GetService(typeof(ApplicationLifetimeService)) as ApplicationLifetimeService;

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

    public ModelSettingsViewModel ModelSettings =>
        services.GetRequiredService<ModelSettingsViewModel>();

    public SystemSettingsViewModel SystemSettings =>
        services.GetRequiredService<SystemSettingsViewModel>();
}
