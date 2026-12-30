using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 工位供电模式：产品实际靠什么上电。
/// <list type="bullet">
/// <item><see cref="Automatic"/>（自动）：供电类型按产品属性与配方共同判定；配方字段与电池标记冲突时
/// 以产品为准（历史配方不至于卡住生产），但冲突仍记录在方案里。</item>
/// <item><see cref="Relay"/>（继电器）：工位继电器直供产品，不占用程控电源；
/// 电压/频率由现场外部供电提供，标定档按稳定后的实测电压选择。</item>
/// <item><see cref="Programmable"/>（程控）：供电类型取配方字段；电池产品仍强制直流（产品级安全约束），
/// 配方与电池标记冲突必须上报，界面与报告都要写明。</item>
/// </list>
/// </summary>
public enum SupplyMode
{
    /// <summary>自动：台架按可用设备与产品属性自动判定供电方案。</summary>
    Automatic = 0,
    /// <summary>继电器：继电器直供，不使用程控电源。</summary>
    Relay = 1,
    /// <summary>程控：按配方供电类型使用程控电源（交流 PA63000 / 直流 PSU）。</summary>
    Programmable = 2,
}

/// <summary>
/// 工位硬件可用性：两路程控电源是否启用、是否在线，以及工位当前的供电模式。
/// 主界面、测试引擎、设备诊断、配方验证、报告生成全部以它作为输入，
/// 避免各处各自判断「这台电源到底能不能用」。
/// </summary>
public readonly record struct HardwareAvailability(
    SupplyMode Mode = SupplyMode.Programmable,
    bool AcEnabled = false,
    bool AcConnected = false,
    bool DcEnabled = false,
    bool DcConnected = false)
{
    /// <summary>交流变频电源（PA63000）是否已启用且在线。</summary>
    public bool AcOnline => AcEnabled && AcConnected;

    /// <summary>数控直流电源（PSU）是否已启用且在线。</summary>
    public bool DcOnline => DcEnabled && DcConnected;

    /// <summary>按当前运行设置与实际连接状态构造可用性快照。</summary>
    public static HardwareAvailability FromSettings(
        AppRuntimeSettings settings,
        bool acConnected,
        bool dcConnected,
        SupplyMode? mode = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new HardwareAvailability(
            mode ?? SupplyPlanResolver.BenchModeOf(settings),
            settings.EnableAcPowerSource,
            acConnected,
            settings.EnablePowerSupply,
            dcConnected);
    }

    /// <summary>
    /// 仅做配方级校验时使用：忽略硬件在线状态。
    /// 配方校验只关心供电类型、目标设备与冲突，在线与否由现场判定。
    /// </summary>
    public static HardwareAvailability RecipeOnly { get; } =
        new(SupplyMode.Programmable, true, true, true, true);
}

/// <summary>
/// 供电方案解析结果：全系统唯一真源。
/// 主界面显示、测试引擎上电、设备诊断、配方验证、报告生成都必须用这一份结果，
/// 同一个配置在任何地方看到的供电方案都必须一致。
/// </summary>
public sealed record SupplyPlan
{
    /// <summary>供电模式（自动 / 继电器 / 程控）。</summary>
    public SupplyMode Mode { get; init; } = SupplyMode.Programmable;

    /// <summary>生效供电类型（交流/直流）。全系统只认这一个值。</summary>
    public PowerSupplyType SupplyType { get; init; } = PowerSupplyType.Ac;

    /// <summary>配方里配置的原始供电类型（未经电池产品规则改写）。</summary>
    public PowerSupplyType ConfiguredSupplyType { get; init; } = PowerSupplyType.Ac;

    /// <summary>是否电池供电产品。</summary>
    public bool IsBatteryProduct { get; init; }

    /// <summary>实际承担供电的设备：交流 → PA63000，直流 → PSU；继电器直供时为 null。</summary>
    public SupplyDeviceKind? Device { get; init; }

    /// <summary>所需程控设备是否已启用。</summary>
    public bool DeviceEnabled { get; init; }

    /// <summary>所需程控设备是否在线。</summary>
    public bool DeviceOnline { get; init; }

    /// <summary>本次是否具备供电条件。</summary>
    public bool IsAvailable { get; init; }

    /// <summary>配方供电类型与电池产品标记是否冲突（必须提示人工修正配方）。</summary>
    public bool HasConfigurationConflict { get; init; }

    /// <summary>不可用/冲突原因码，见 <see cref="SupplyPlanReasonCodes"/>。</summary>
    public string ReasonCode { get; init; } = SupplyPlanReasonCodes.None;

    /// <summary>试验电压（V）。</summary>
    public double TestVoltage { get; init; }

    /// <summary>额定频率（Hz）；直流供电不设频率，取 0。</summary>
    public double RatedFrequencyHz { get; init; }

    /// <summary>限流（A）。</summary>
    public double CurrentLimitA { get; init; }

    /// <summary>是否需要程控电源（继电器直供为 false）。</summary>
    public bool RequiresProgrammableDevice => Device.HasValue;

    /// <summary>生效供电类型是否为直流。</summary>
    public bool IsDc => SupplyType == PowerSupplyType.Dc;

    /// <summary>设备名称：PA63000 / PSU / 继电器。</summary>
    public string DeviceName => Device switch
    {
        SupplyDeviceKind.AcPowerSource => "PA63000",
        SupplyDeviceKind.DcPowerSupply => "PSU",
        _ => "Relay",
    };

    /// <summary>是否用程控直流电源替代电池测试。</summary>
    public bool IsBatterySubstitute => IsBatteryProduct && Device == SupplyDeviceKind.DcPowerSupply;
}

/// <summary>供电方案原因码；与界面资源键一一对应，便于日志、报告与本地化。</summary>
public static class SupplyPlanReasonCodes
{
    /// <summary>无异常。</summary>
    public const string None = "";
    /// <summary>交流变频电源未启用。</summary>
    public const string AcSourceDisabled = "AcSourceDisabled";
    /// <summary>交流变频电源未连接。</summary>
    public const string AcSourceOffline = "AcSourceOffline";
    /// <summary>数控直流电源未启用。</summary>
    public const string DcSupplyDisabled = "DcSupplyDisabled";
    /// <summary>数控直流电源未连接。</summary>
    public const string DcSupplyOffline = "DcSupplyOffline";
    /// <summary>继电器直供：不占用程控电源。</summary>
    public const string RelayDirectSupply = "RelayDirectSupply";
    /// <summary>配方供电类型与电池产品标记冲突。</summary>
    public const string BatteryProductTypeConflict = "BatteryProductTypeConflict";
    /// <summary>配方里的试验电压/频率/限流非法。</summary>
    public const string InvalidConfiguration = "InvalidConfiguration";
}

/// <summary>统一供电方案解析服务：所有模块共用同一份判定。</summary>
public interface ISupplyPlanResolver
{
    /// <summary>按配方与工位硬件状态解析本次的供电方案。</summary>
    SupplyPlan ResolveSupplyPlan(VacuumModelSetting model, HardwareAvailability hardware);
}

/// <summary>
/// 默认供电方案解析器。纯函数式实现，不碰硬件，便于单测覆盖全部组合。
/// </summary>
public sealed class SupplyPlanResolver : ISupplyPlanResolver
{
    /// <summary>共享实例（本解析无状态，可安全共享）。</summary>
    public static SupplyPlanResolver Default { get; } = new();

    /// <summary>
    /// 解析供电方案：
    /// <list type="bullet">
    /// <item>供电类型：电池产品强制直流（产品级安全约束），其余取配方字段；</item>
    /// <item>设备：交流 → PA63000，直流 → 数控直流电源；继电器模式不使用程控电源；</item>
    /// <item>可用性：所需设备必须「已启用 + 在线」，否则不可用并给出原因码；</item>
    /// <item>冲突：配方字段与电池标记冲突时必须上报。</item>
    /// </list>
    /// </summary>
    public SupplyPlan ResolveSupplyPlan(VacuumModelSetting model, HardwareAvailability hardware)
    {
        ArgumentNullException.ThrowIfNull(model);

        PowerSupplyType configured = model.PowerSupplyType;
        bool battery = model.IsBatteryProduct;
        PowerSupplyType effective = SupplyTypeRules.EffectiveSupplyType(battery, configured);

        double voltage = model.EffectiveTestVoltage;
        double frequency = effective == PowerSupplyType.Dc ? 0 : model.RatedFrequencyHz;
        double currentLimit = model.EffectiveCurrentLimitA;

        bool conflict = battery && configured == PowerSupplyType.Ac;

        if (hardware.Mode == SupplyMode.Relay)
        {
            // 继电器直供：不占用程控电源，可用性由 IO 继电器状态另行判定。
            return new SupplyPlan
            {
                Mode = SupplyMode.Relay,
                SupplyType = effective,
                ConfiguredSupplyType = configured,
                IsBatteryProduct = battery,
                Device = null,
                DeviceEnabled = false,
                DeviceOnline = false,
                IsAvailable = true,
                HasConfigurationConflict = conflict,
                ReasonCode = SupplyPlanReasonCodes.RelayDirectSupply,
                TestVoltage = voltage,
                RatedFrequencyHz = frequency,
                CurrentLimitA = currentLimit
            };
        }

        SupplyDeviceKind device = effective == PowerSupplyType.Dc
            ? SupplyDeviceKind.DcPowerSupply
            : SupplyDeviceKind.AcPowerSource;

        bool enabled = effective == PowerSupplyType.Dc ? hardware.DcEnabled : hardware.AcEnabled;
        bool connected = effective == PowerSupplyType.Dc ? hardware.DcConnected : hardware.AcConnected;

        bool invalid = !double.IsFinite(voltage) || voltage <= 0
            || !double.IsFinite(currentLimit) || currentLimit <= 0
            || (effective == PowerSupplyType.Ac && (!double.IsFinite(frequency) || frequency <= 0));

        string reason;
        if (invalid)
        {
            reason = SupplyPlanReasonCodes.InvalidConfiguration;
        }
        else if (!enabled)
        {
            reason = device == SupplyDeviceKind.DcPowerSupply
                ? SupplyPlanReasonCodes.DcSupplyDisabled
                : SupplyPlanReasonCodes.AcSourceDisabled;
        }
        else if (!connected)
        {
            reason = device == SupplyDeviceKind.DcPowerSupply
                ? SupplyPlanReasonCodes.DcSupplyOffline
                : SupplyPlanReasonCodes.AcSourceOffline;
        }
        else
        {
            reason = SupplyPlanReasonCodes.None;
        }

        return new SupplyPlan
        {
            Mode = hardware.Mode,
            SupplyType = effective,
            ConfiguredSupplyType = configured,
            IsBatteryProduct = battery,
            Device = device,
            DeviceEnabled = enabled,
            DeviceOnline = connected,
            IsAvailable = enabled && connected && !invalid,
            HasConfigurationConflict = conflict,
            ReasonCode = reason,
            TestVoltage = voltage,
            RatedFrequencyHz = frequency,
            CurrentLimitA = currentLimit
        };
    }

    /// <summary>
    /// 工位供电模式推导（唯一出处，避免各处各写一套）：
    /// <list type="bullet">
    /// <item>两路程控电源都启用 → 程控：严格按配方供电类型选设备；</item>
    /// <item>只启用一路 → 自动：由台架按可用设备与产品属性判定；</item>
    /// <item>两路都没启用 → 继电器：工位用继电器直供产品。</item>
    /// </list>
    /// </summary>
    public static SupplyMode BenchModeOf(AppRuntimeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        bool ac = settings.EnableAcPowerSource;
        bool dc = settings.EnablePowerSupply;

        if (!ac && !dc) return SupplyMode.Relay;
        if (ac && dc) return SupplyMode.Programmable;
        return SupplyMode.Automatic;
    }
}
