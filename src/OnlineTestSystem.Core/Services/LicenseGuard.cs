namespace OnlineTestSystem.Core.Services;

/// <summary>运行时授权守卫配置（由宿主在启动校验通过后设置）。</summary>
public sealed class LicenseGuardOptions
{
    public required string LicensePath { get; init; }
    public IReadOnlyList<string> StatePaths { get; init; } = Array.Empty<string>();
    public bool UseRegistryState { get; init; }
    public string? PublicKeyPem { get; init; }
}

/// <summary>
/// 多点授权校验守卫：启动后由 <see cref="Configure"/> 注入授权文件与状态副本位置，
/// 之后在测试启动、产品放行、周期巡检、关键操作等位置重复执行真实校验（读文件 + 验签 + 机器码 + 时钟状态）。
/// <para>
/// 未配置时 <see cref="Check()"/> 视为通过，避免单元测试/离线工具被授权模块阻断；
/// 生产程序启动时会在进入主界面前完成配置，配置失败即退出。
/// </para>
/// </summary>
public static class LicenseGuard
{
    private static readonly object Gate = new();
    private static LicenseGuardOptions? _options;
    private static MachineLicenseValidationResult? _lastResult;
    private static DateTime _lastCheckedUtc;

    public static bool IsConfigured => Volatile.Read(ref _options) != null;
    public static MachineLicenseValidationResult? LastResult => _lastResult;
    public static DateTime LastCheckedUtc => _lastCheckedUtc;

    public static void Configure(LicenseGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.LicensePath))
            throw new ArgumentException("LicensePath is required.", nameof(options));
        lock (Gate)
        {
            _options = options;
            _lastResult = null;
            _lastCheckedUtc = default;
        }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            _options = null;
            _lastResult = null;
            _lastCheckedUtc = default;
        }
    }

    /// <summary>执行一次真实授权校验并记录结果；未配置时抛出异常。</summary>
    public static MachineLicenseValidationResult Validate()
    {
        LicenseGuardOptions options = _options
            ?? throw new InvalidOperationException("License guard is not configured.");
        lock (Gate)
        {
            string? primaryState = options.StatePaths.Count > 0 ? options.StatePaths[0] : null;
            string[]? extraStates = options.StatePaths.Count > 1
                ? options.StatePaths.Skip(1).ToArray()
                : null;
            MachineLicenseValidationResult result = MachineBindingVerifier.VerifyFile(
                options.LicensePath,
                machineCode: null,
                today: null,
                statePath: primaryState,
                publicKeyPem: options.PublicKeyPem,
                additionalStatePaths: extraStates,
                useRegistryState: options.UseRegistryState);
            _lastResult = result;
            _lastCheckedUtc = DateTime.UtcNow;
            return result;
        }
    }

    /// <summary>未配置时放行（测试/工具）；已配置时执行真实校验并返回是否有效。</summary>
    public static bool Check()
    {
        if (!IsConfigured) return true;
        return Validate().IsValid;
    }

    public static bool Check(out MachineLicenseValidationResult result)
    {
        if (!IsConfigured)
        {
            result = new MachineLicenseValidationResult(
                true, "NotConfigured", "License guard is not configured.");
            return true;
        }
        result = Validate();
        return result.IsValid;
    }
}
