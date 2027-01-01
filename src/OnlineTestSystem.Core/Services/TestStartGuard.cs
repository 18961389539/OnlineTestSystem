using System.Text.RegularExpressions;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// SN 连续子串比对的唯一判定口径：启动守卫与主界面扫码状态共用，避免两处规则漂移。
/// 判定串必须出现在 SN 中（不区分大小写）；启用却未配置判定串视为不合法，拒绝放行。
/// </summary>
public static class BarcodeMatchRule
{
    public static bool IsSatisfied(VacuumModelSetting model, string? barcode)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (!model.BarcodeMatchEnabled) return true;

        string value = barcode?.Trim() ?? string.Empty;
        string expected = model.BarcodeMatchText?.Trim() ?? string.Empty;
        return expected.Length > 0
            && value.Length > 0 && value.Length <= 64 && !value.Any(char.IsControl)
            && value.Contains(expected, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 条码/SN 合法性判定的唯一口径：启动守卫与界面扫码确认/状态提示共用，
/// 避免「界面认为合格可以自动开测、守卫却拒绝」或反过来的规则漂移。
/// </summary>
public static class BarcodeValidation
{
    /// <summary>完整 SN 合格判定：SN 比对规则与条码格式/正则同时满足。</summary>
    public static bool IsValid(VacuumModelSetting model, string? barcode)
    {
        ArgumentNullException.ThrowIfNull(model);
        return BarcodeMatchRule.IsSatisfied(model, barcode)
            && IsFormatValid(barcode, model.BarcodePattern);
    }

    /// <summary>条码格式判定：非空、≤64 字符、无控制字符；配置了正则时必须匹配。</summary>
    public static bool IsFormatValid(string? barcode, string? pattern)
    {
        var value = barcode?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.Length > 64 || value.Any(char.IsControl))
            return false;

        if (string.IsNullOrWhiteSpace(pattern))
            return true;

        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

/// <summary>禁止启动原因码；与界面资源键一一对应，便于日志与本地化。</summary>
public static class StartBlockCodes
{
    public const string None = "";
    public const string EmergencyStop = "StartBlockedEmergencyStop";
    public const string Testing = "StartBlockedTesting";
    public const string UnsafeOutputs = "StartBlockedUnsafeOutputs";
    public const string ConfigurationBlocked = "StartBlockedConfiguration";
    public const string PhaseNotReady = "StartBlockedPhaseNotReady";
    public const string DevicesDisconnected = "StartBlockedDevicesDisconnected";
    public const string ElectricUnavailable = "StartBlockedElectricUnavailable";
    public const string SupplyNotReady = "StartBlockedSupplyNotReady";
    public const string RecipeInvalid = "StartBlockedRecipeInvalid";
    public const string CalibrationInvalid = "StartBlockedCalibrationInvalid";
    public const string SaveFailurePending = "StartBlockedSaveFailurePending";
    public const string PreviousUnitNotCleared = "StartBlockedPreviousUnitNotCleared";
    public const string BarcodeInvalid = "StartBlockedBarcodeInvalid";
    public const string BarcodeMatchInvalid = "StartBlockedBarcodeMatchInvalid";
    public const string DiskSpaceBlocked = "StartBlockedDiskSpace";
}

public sealed record StartCheckResult(bool Allowed, string ReasonCode = StartBlockCodes.None, string Message = "")
{
    public static StartCheckResult Pass { get; } = new(true);

    public static StartCheckResult Deny(string reasonCode, string message) => new(false, reasonCode, message);
}

/// <summary>
/// 启动入口（手动按钮/快捷键）共用的判定输入。
/// 由宿主/引擎填充现场状态，守卫只做纯判定，不直接访问硬件或界面。
/// </summary>
public sealed record TestStartContext
{
    public required TestPhase Phase { get; init; }
    public bool IsTesting { get; init; }
    /// <summary>急停输入当前处于有效（按下）状态；此时任何启动入口都必须拒绝。</summary>
    public bool EmergencyStopActive { get; init; }
    public bool ConfigurationBlocked { get; init; }
    /// <summary>磁盘可用空间低于安全阈值；此时任何启动入口都必须拒绝。</summary>
    public bool DiskSpaceBlocked { get; init; }
    public bool DevicesConnected { get; init; }
    /// <summary>
    /// 旧版手动测试模式：不读取电参数仪、不自动上电，电参数在开测时人工输入一次。
    /// 此模式下不要求电参数仪在线或供电设备就绪。
    /// </summary>
    public bool ManualTestMode { get; init; }
    public bool IsLiveElectricAvailable { get; init; } = true;
    /// <summary>
    /// 工位供电模式（见 <see cref="SupplyMode"/>）：只有继电器直供才不依赖程控电源就绪。
    /// </summary>
    public SupplyMode SupplyMode { get; init; } = SupplyMode.Programmable;
    public bool SupplyReady { get; init; }
    public VacuumModelSetting? Model { get; init; }
    /// <summary>全局试验电压（V，旧版 RATEVOLTAGE）；0 时回退配方字段仅用于测试兼容。</summary>
    public double TestVoltage { get; init; }
    /// <summary>统一标定系数（不再分 Amend3a / Amend3b 两档）。</summary>
    public CalibrationProfile? Calibration { get; init; }
    public bool PreviousUnitCleared { get; init; } = true;
    public bool OutputsSafe { get; init; } = true;
    public bool HasPendingSaveFailure { get; init; }
    public string Barcode { get; init; } = string.Empty;
    public bool BarcodeRequired { get; init; }
}

/// <summary>
/// 统一的启动条件裁决服务。所有启动入口必须共用这一处判断，
/// 不允许某个入口绕开检查直接调用测试序列。
/// </summary>
public interface ITestStartGuard
{
    StartCheckResult Evaluate(TestStartContext context);
}

/// <summary>
/// 默认启动守卫：按固定优先级检查状态、设备、供电、配方、标定档、
/// 上一件产品复位、输出安全、保存失败与条码，返回首个失败原因。
/// </summary>
public sealed class TestStartGuard : ITestStartGuard
{
    private readonly Func<string, string?>? _localize;

    public TestStartGuard(Func<string, string?>? localize = null) => _localize = localize;

    private string L(string key, string fallback) => _localize?.Invoke(key) ?? fallback;

    public StartCheckResult Evaluate(TestStartContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.EmergencyStopActive)
            return Deny(StartBlockCodes.EmergencyStop,
                "The emergency stop is pressed. Clear the fault and reset the emergency stop button before starting a test.");

        if (context.IsTesting)
            return Deny(StartBlockCodes.Testing, "A test is already running.");

        if (context.Phase == TestPhase.Unsafe || !context.OutputsSafe)
            return Deny(StartBlockCodes.UnsafeOutputs,
                "Outputs could not be confirmed safe. Keep the bench powered off and contact maintenance.");

        if (context.ConfigurationBlocked)
            return Deny(StartBlockCodes.ConfigurationBlocked,
                "The active recipe is invalid. Production is paused until the configuration is fixed.");

        if (context.DiskSpaceBlocked)
            return Deny(StartBlockCodes.DiskSpaceBlocked,
                "Free disk space is below the safety threshold. Free space or contact maintenance.");

        // 上一件产品尚未断电复位时，即使界面还停留在 Completed/Failed 提示，
        // 也应给出比「状态不允许」更具体、可行动的原因。
        if (!context.PreviousUnitCleared)
            return Deny(StartBlockCodes.PreviousUnitNotCleared,
                "The previous unit has not met the power-off reset condition.");

        if (context.Phase != TestPhase.WaitingStart)
            return Deny(StartBlockCodes.PhaseNotReady,
                $"The bench is not ready to start a test (phase: {context.Phase}).");

        if (!context.DevicesConnected)
            return Deny(StartBlockCodes.DevicesDisconnected,
                "A required device is disconnected. Check the connected equipment.");

        if (!context.ManualTestMode)
        {
            if (!context.IsLiveElectricAvailable)
                return Deny(StartBlockCodes.ElectricUnavailable,
                    "The electric meter is unavailable. Check the meter connection.");

            // 继电器直供不占用程控电源：此时「程控电源未就绪」不是拒绝启动的理由。
            // 手动测试模式与旧版一致：既不读电表也不自动上电，因此也不要求供电设备就绪。
            if (context.SupplyMode != SupplyMode.Relay && !context.SupplyReady)
                return Deny(StartBlockCodes.SupplyNotReady,
                    "The programmable supply required by the recipe is not ready or not connected.");
        }

        var model = context.Model;
        double testVoltage = ResolveTestVoltage(context);
        if (model == null || string.IsNullOrWhiteSpace(model.ModelName)
            || !model.EffectiveStepOrder.Any(model.IsStepEnabled)
            || !double.IsFinite(testVoltage) || testVoltage <= 0)
            return Deny(StartBlockCodes.RecipeInvalid,
                "The active recipe is invalid. Check the recipe settings.");

        if (!IsCalibrationValid(context))
            return Deny(StartBlockCodes.CalibrationInvalid,
                "The calibration coefficients are missing or invalid.");

        if (context.HasPendingSaveFailure)
            return Deny(StartBlockCodes.SaveFailurePending,
                "One or more test results have not been saved. Retry saving before starting the next test.");

        if (context.BarcodeRequired)
        {
            if (!BarcodeMatchRule.IsSatisfied(model, context.Barcode))
                return Deny(StartBlockCodes.BarcodeMatchInvalid,
                    "The scanned SN does not contain the required text configured in the recipe.");
            if (!BarcodeValidation.IsFormatValid(context.Barcode, model.BarcodePattern))
                return Deny(StartBlockCodes.BarcodeInvalid,
                    "Scan a valid barcode before starting the test.");
        }

        return StartCheckResult.Pass;
    }

    private StartCheckResult Deny(string code, string fallback) => StartCheckResult.Deny(code, L(code, fallback));

    private static double ResolveTestVoltage(TestStartContext c)
    {
        if (double.IsFinite(c.TestVoltage) && c.TestVoltage > 0) return c.TestVoltage;
        // 测试上下文未注入全局电压时回退配方字段，兼容旧调用；生产路径始终注入全局设置。
        return c.Model?.EffectiveTestVoltage ?? 0;
    }

    private static bool IsCalibrationValid(TestStartContext c)
        => c.Calibration != null && HasValidCoefficients(c.Calibration);

    private static bool HasValidCoefficients(CalibrationProfile p) =>
        double.IsFinite(p.KP2) && p.KP2 > 0
        && double.IsFinite(p.KEta) && p.KEta > 0
        && double.IsFinite(p.KOpenQ) && p.KOpenQ > 0
        && double.IsFinite(p.KOpenCur) && p.KOpenCur > 0
        && double.IsFinite(p.KOpenPow) && p.KOpenPow > 0
        && double.IsFinite(p.KShutH) && p.KShutH > 0
        && double.IsFinite(p.KRpm) && p.KRpm > 0
        && double.IsFinite(p.StandardVoltage) && p.StandardVoltage > 0
        && CalibrationHoleFactors.IsValidJson(p.HoleFactorsJson);

}
