using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 工位供电模式。保留枚举与解析结果字段用于界面/报告兼容：
/// 交流供电使用 HEC-1110（PA63000 协议）变频电源程控输出；
/// 直流供电使用数控直流电源（PSU）并叠加静态电压补偿，经直流供电继电器送到产品。
/// </summary>
public enum SupplyMode
{
    /// <summary>自动：保留值，旧版电压逻辑下不再参与解析。</summary>
    Automatic = 0,
    /// <summary>继电器直供（保留兼容；交流/直流均使用程控电源）。</summary>
    Relay = 1,
    /// <summary>程控（直流供电使用 PSU）。</summary>
    Programmable = 2,
}

/// <summary>
/// 工位硬件可用性：两路电源是否启用、是否在线。
/// 主界面、测试引擎、配方验证、报告生成全部以它作为输入。
/// </summary>
public readonly record struct HardwareAvailability(
    SupplyMode Mode = SupplyMode.Programmable,
    bool AcEnabled = false,
    bool AcConnected = false,
    bool DcEnabled = false,
    bool DcConnected = false)
{
    /// <summary>交流变频电源（HEC-1110）是否已启用且在线。</summary>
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
    /// </summary>
    public static HardwareAvailability RecipeOnly { get; } =
        new(SupplyMode.Programmable, true, true, true, true);
}

/// <summary>
/// 供电方案解析结果：全系统唯一真源。
/// 主界面显示、测试引擎上电、配方验证、报告生成都使用这一份结果。
/// </summary>
public sealed record SupplyPlan
{
    /// <summary>供电模式：交流 HEC-1110 / 直流 PSU 均为程控。</summary>
    public SupplyMode Mode { get; init; } = SupplyMode.Programmable;

    /// <summary>生效供电类型（交流/直流）。全系统只认这一个值。</summary>
    public PowerSupplyType SupplyType { get; init; } = PowerSupplyType.Ac;

    /// <summary>配方里配置的原始供电类型（未经电池产品规则改写）。</summary>
    public PowerSupplyType ConfiguredSupplyType { get; init; } = PowerSupplyType.Ac;

    /// <summary>是否电池供电产品。</summary>
    public bool IsBatteryProduct { get; init; }

    /// <summary>实际承担供电的程控设备：交流 → HEC-1110；直流 → PSU。</summary>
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

    /// <summary>试验电压（V），来自全局设置（旧版 RATEVOLTAGE）。</summary>
    public double TestVoltage { get; init; }

    /// <summary>额定频率（Hz）；直流供电不设频率，取 0。</summary>
    public double RatedFrequencyHz { get; init; }

    /// <summary>程控电源限流（A）；按配方生效供电类型取设备最大电流为默认值。</summary>
    public double CurrentLimitA { get; init; }

    /// <summary>是否需要程控电源（交/直流均使用程控电源）。</summary>
    public bool RequiresProgrammableDevice => Device.HasValue;

    /// <summary>生效供电类型是否为直流。</summary>
    public bool IsDc => SupplyType == PowerSupplyType.Dc;

    /// <summary>设备名称：PSU / Relay。</summary>
    public string DeviceName => Device switch
    {
        SupplyDeviceKind.AcPowerSource => "HEC-1110",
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
    /// <summary>交流变频电源未启用（保留兼容，旧版电压逻辑下不再使用）。</summary>
    public const string AcSourceDisabled = "AcSourceDisabled";
    /// <summary>交流变频电源未连接（保留兼容，旧版电压逻辑下不再使用）。</summary>
    public const string AcSourceOffline = "AcSourceOffline";
    /// <summary>数控直流电源未启用。</summary>
    public const string DcSupplyDisabled = "DcSupplyDisabled";
    /// <summary>数控直流电源未连接。</summary>
    public const string DcSupplyOffline = "DcSupplyOffline";
    /// <summary>继电器直供：不占用程控电源。</summary>
    public const string RelayDirectSupply = "RelayDirectSupply";
    /// <summary>配方供电类型与电池产品标记冲突。</summary>
    public const string BatteryProductTypeConflict = "BatteryProductTypeConflict";
    /// <summary>全局试验电压非法。</summary>
    public const string InvalidConfiguration = "InvalidConfiguration";
}

/// <summary>统一供电方案解析服务：所有模块共用同一份判定。</summary>
public interface ISupplyPlanResolver
{
    /// <summary>按配方、工位硬件状态与全局试验电压解析本次的供电方案。</summary>
    SupplyPlan ResolveSupplyPlan(VacuumModelSetting model, HardwareAvailability hardware, double testVoltage);
}

/// <summary>
/// 旧版电压口径解析器（纯函数，可单测覆盖全部组合）：
/// <list type="bullet">
/// <item>电池产品强制直流，其余取配方字段；</item>
/// <item>交流供电：HEC-1110 变频电源程控，要求「已启用 + 在线」且试验电压有效；</item>
/// <item>直流供电：PSU 程控，要求「已启用 + 在线」且试验电压有效；</item>
/// <item>冲突：配方字段与电池标记冲突时必须上报。</item>
/// </list>
/// </summary>
public sealed class SupplyPlanResolver : ISupplyPlanResolver
{
    /// <summary>共享实例（本解析无状态，可安全共享）。</summary>
    public static SupplyPlanResolver Default { get; } = new();

    public SupplyPlan ResolveSupplyPlan(VacuumModelSetting model, HardwareAvailability hardware, double testVoltage)
    {
        ArgumentNullException.ThrowIfNull(model);

        PowerSupplyType configured = model.PowerSupplyType;
        bool battery = model.IsBatteryProduct;
        PowerSupplyType effective = SupplyTypeRules.EffectiveSupplyType(battery, configured);

        bool conflict = battery && configured == PowerSupplyType.Ac;
        bool voltageValid = double.IsFinite(testVoltage) && testVoltage > 0;
        double frequency = effective == PowerSupplyType.Dc ? 0 : model.RatedFrequencyHz;
        double currentLimit = model.EffectiveCurrentLimitA;

        if (effective == PowerSupplyType.Ac)
        {
            // 交流供电：HEC-1110 变频电源程控输出，需启用且在线。
            bool acEnabled = hardware.AcEnabled;
            bool acConnected = hardware.AcConnected;
            string acReason = !voltageValid
                ? SupplyPlanReasonCodes.InvalidConfiguration
                : !acEnabled
                    ? SupplyPlanReasonCodes.AcSourceDisabled
                    : !acConnected
                        ? SupplyPlanReasonCodes.AcSourceOffline
                        : SupplyPlanReasonCodes.None;
            return new SupplyPlan
            {
                Mode = SupplyMode.Programmable,
                SupplyType = effective,
                ConfiguredSupplyType = configured,
                IsBatteryProduct = battery,
                Device = SupplyDeviceKind.AcPowerSource,
                DeviceEnabled = acEnabled,
                DeviceOnline = acConnected,
                IsAvailable = voltageValid && acEnabled && acConnected,
                HasConfigurationConflict = conflict,
                ReasonCode = acReason,
                TestVoltage = testVoltage,
                RatedFrequencyHz = frequency,
                CurrentLimitA = currentLimit
            };
        }

        // 旧版直流供电：PSU 程控输出 + 直流继电器接通产品。
        bool enabled = hardware.DcEnabled;
        bool connected = hardware.DcConnected;
        string reason = !voltageValid
            ? SupplyPlanReasonCodes.InvalidConfiguration
            : !enabled
                ? SupplyPlanReasonCodes.DcSupplyDisabled
                : !connected
                    ? SupplyPlanReasonCodes.DcSupplyOffline
                    : SupplyPlanReasonCodes.None;

        return new SupplyPlan
        {
            Mode = SupplyMode.Programmable,
            SupplyType = effective,
            ConfiguredSupplyType = configured,
            IsBatteryProduct = battery,
            Device = SupplyDeviceKind.DcPowerSupply,
            DeviceEnabled = enabled,
            DeviceOnline = connected,
            IsAvailable = voltageValid && enabled && connected,
            HasConfigurationConflict = conflict,
            ReasonCode = reason,
            TestVoltage = testVoltage,
            RatedFrequencyHz = 0,
            CurrentLimitA = currentLimit
        };
    }

    /// <summary>
    /// 工位供电模式推导（保留兼容）：两路程控电源都启用 → 程控；只启用一路 → 自动；都未启用 → 继电器。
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
