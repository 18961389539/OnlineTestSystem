using System.Windows;
using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;
using Serilog;

namespace OnlineTestSystem.Wpf.ViewModels;

/// <summary>
/// MainViewModel 的就绪灯部分（partial 拆分，主文件为 MainViewModel.cs）。
/// <para>
/// 这里只做一件事：把散落在各处的既有状态<b>汇总成 5 行给人看</b>。
/// 不发起探测、不查库（待补存计数读的是本地队列文件），
/// 也不重复表达顶部告警条已经在说的红色结论。
/// </para>
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// 最近一次全开步骤"系数生效前"的读数，供标定页试算预览。
    /// 只读转发引擎的字段，本身不参与任何判定。
    /// </summary>
    public CalibrationRawSample? LastRawSample => _engine.LastRawSample;

    /// <summary>开班 / 换型就绪灯。界面绑定它，逻辑全在 <see cref="ReadinessViewModel"/> 内。</summary>
    public ReadinessViewModel Readiness { get; } = new();

    /// <summary>
    /// 待补存队列长度缓存。设备健康事件每 2 秒触发一次就绪重算，
    /// 不能每次都去枚举队列目录（那是文件 IO）；只在入队 / 重放 / 启动这三处刷新。
    /// </summary>
    private int _pendingCount;

    /// <summary>队列真的变了才调它：落库失败入队、重放成功、启动补存。</summary>
    private void RefreshPendingCount() => _pendingCount = _pendingStore?.Count() ?? 0;

    /// <summary>设备健康状态翻转（后台线程触发）→ 回到 UI 线程重算就绪灯。</summary>
    private void OnDeviceHealthChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            UpdateHardwareConnectionStatus();
            RefreshReadiness();
            return;
        }

        // 后台健康循环直接改绑定集合会抛"另一个线程拥有该集合"，
        // 这里必须排队回 UI 线程。
        dispatcher.BeginInvoke(new Action(() =>
        {
            UpdateHardwareConnectionStatus();
            RefreshReadiness();
        }));
    }

    /// <summary>
    /// 重算就绪灯。任何影响这 5 项的状态变化都要调一次：
    /// 载入配方、硬件告警变化、配置阻断/恢复、结果落库失败、设备健康翻转。
    /// </summary>
    private void RefreshReadiness()
    {
        try
        {
            var settings = RuntimeSettings;
            var model = ActiveModel;

            // 未启用的电源类设备不参与就绪判定
            var devices = (_healthMonitor?.GetSnapshot() ?? Array.Empty<DeviceHealthSnapshot>())
                .Where(d => d.Device switch
                {
                    DeviceKind.PowerSupply => settings.EnablePowerSupply,
                    DeviceKind.AcPowerSource => settings.EnableAcPowerSource,
                    _ => true
                })
                .ToArray();

            Readiness.Update(new ReadinessInputs(
                Devices: devices,
                MockMode: IsMockMode || settings.UseMockHardware,
                ConfigurationBlocked: _configurationBlocked,
                ActiveModelName: model?.ModelName ?? string.Empty,
                TemperatureC: settings.DefaultTempC,
                HumidityRh: settings.DefaultHumidityRh,
                PressureKpa: settings.DefaultPressureKpa,
                UseBarcode: model?.UseBarcode ?? false,
                AutoPrintLabel: model?.AutoPrintLabel ?? false,
                PrinterName: settings.LabelPrinterName,
                PendingRecords: _pendingCount));
        }
        catch (Exception ex)
        {
            // 就绪灯只是辅助信息：它自己出错绝不能把主测试台带崩。
            Log.Warning(ex, "Readiness refresh failed");
        }
    }
}
