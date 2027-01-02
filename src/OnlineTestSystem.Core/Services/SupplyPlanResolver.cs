using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 工位两路电源的在线状态。供电类型由配方决定，这里只区分对应电源当前是否连接。
/// </summary>
public readonly record struct HardwareAvailability(
    bool AcConnected = false,
    bool DcConnected = false)
{
    /// <summary>
    /// 仅做配方级校验时使用：忽略硬件在线状态。
    /// </summary>
    public static HardwareAvailability RecipeOnly { get; } = new(true, true);
}

/// <summary>
/// 供电方案解析结果：全系统唯一真源。
/// 主界面显示、测试引擎上电、配方验证、报告生成都使用这一份结果。
/// </summary>
public sealed record SupplyPlan
{
    /// <summary>生效供电类型（交流/直流）。全系统只认这一个值。</summary>
    public PowerSupplyType SupplyType { get; init; } = PowerSupplyType.Ac;

    /// <summary>配方里配置的原始供电类型（未经电池产品规则改写）。</summary>
    public PowerSupplyType ConfiguredSupplyType { get; init; } = PowerSupplyType.Ac;

    /// <summary>是否电池供电产品。</summary>
    public bool IsBatteryProduct { get; init; }

    /// <summary>实际承担供电的程控设备：交流 → HEC-1110；直流 → PSU。</summary>
    public SupplyDeviceKind? Device { get; init; }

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

    /// <summary>生效供电类型是否为直流。</summary>
    public bool IsDc => SupplyType == PowerSupplyType.Dc;

    /// <summary>设备名称：PSU / HEC-1110。</summary>
    public string DeviceName => Device switch
    {
        SupplyDeviceKind.AcPowerSource => "HEC-1110",
        SupplyDeviceKind.DcPowerSupply => "PSU",
        _ => string.Empty,
    };

    /// <summary>是否用程控直流电源替代电池测试。</summary>
    public bool IsBatterySubstitute => IsBatteryProduct && Device == SupplyDeviceKind.DcPowerSupply;
}

/// <summary>供电方案原因码；与界面资源键一一对应，便于日志、报告与本地化。</summary>
public static class SupplyPlanReasonCodes
{
    /// <summary>无异常。</summary>
    public const string None = "";
    /// <summary>交流变频电源未连接。</summary>
    public const string AcSourceOffline = "AcSourceOffline";
    /// <summary>数控直流电源未连接。</summary>
    public const string DcSupplyOffline = "DcSupplyOffline";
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
/// 统一供电方案解析器（纯函数，可单测覆盖全部组合）：
/// <list type="bullet">
/// <item>电池产品强制直流，其余取配方字段；</item>
/// <item>交流供电：HEC-1110 变频电源程控，要求在线且试验电压有效；</item>
/// <item>直流供电：PSU 程控，要求在线且试验电压有效；</item>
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
            // 交流供电：HEC-1110 变频电源程控输出，需在线。
            bool acConnected = hardware.AcConnected;
            string acReason = !voltageValid
                ? SupplyPlanReasonCodes.InvalidConfiguration
                : !acConnected
                    ? SupplyPlanReasonCodes.AcSourceOffline
                    : SupplyPlanReasonCodes.None;
            return new SupplyPlan
            {
                SupplyType = effective,
                ConfiguredSupplyType = configured,
                IsBatteryProduct = battery,
                Device = SupplyDeviceKind.AcPowerSource,
                DeviceOnline = acConnected,
                IsAvailable = voltageValid && acConnected,
                HasConfigurationConflict = conflict,
                ReasonCode = acReason,
                TestVoltage = testVoltage,
                RatedFrequencyHz = frequency,
                CurrentLimitA = currentLimit
            };
        }

        // 直流供电：PSU 程控输出 + 直流继电器接通产品。
        bool connected = hardware.DcConnected;
        string reason = !voltageValid
            ? SupplyPlanReasonCodes.InvalidConfiguration
            : !connected
                ? SupplyPlanReasonCodes.DcSupplyOffline
                : SupplyPlanReasonCodes.None;

        return new SupplyPlan
        {
            SupplyType = effective,
            ConfiguredSupplyType = configured,
            IsBatteryProduct = battery,
            Device = SupplyDeviceKind.DcPowerSupply,
            DeviceOnline = connected,
            IsAvailable = voltageValid && connected,
            HasConfigurationConflict = conflict,
            ReasonCode = reason,
            TestVoltage = testVoltage,
            RatedFrequencyHz = 0,
            CurrentLimitA = currentLimit
        };
    }
}
