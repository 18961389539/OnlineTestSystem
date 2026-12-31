using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 环境替代原因码 / 质量等级 → 面向操作员的本地化短语。
/// <para>
/// Core 层把 <see cref="EnvironmentReasonCodes"/>（SensorNotConfigured 等）和
/// <see cref="EnvironmentDataQuality"/> 枚举值冻结进快照，用于日志、审计与追溯；
/// 这些内部码不能直接拼进界面文本，否则中文界面上会冒出 "SensorNotConfigured"。
/// </para>
/// </summary>
public static class EnvironmentReasonText
{
    /// <summary>
    /// 主界面环境提示：解释「为什么用了默认值」。
    /// 未知原因码不原样暴露，回退到质量等级文案。
    /// </summary>
    public static string ForFallbackHint(string? reasonCode, EnvironmentDataQuality quality)
    {
        string reason = ReasonLabel(reasonCode);
        return reason.Length > 0 ? reason : QualityLabel(quality);
    }

    /// <summary>
    /// 历史详情「质量等级」值：本地化质量 + 可选原因，例如「配置默认值 · 未配置环境传感器」。
    /// 两者都为空/未知时返回空串，由调用方显示「未记录」。
    /// </summary>
    public static string ForQualityDisplay(string? quality, string? reasonCode)
    {
        string qualityLabel = QualityLabel(quality);
        string reasonLabel = ReasonLabel(reasonCode);
        if (qualityLabel.Length == 0) return reasonLabel;
        if (reasonLabel.Length == 0) return qualityLabel;
        return $"{qualityLabel} · {reasonLabel}";
    }

    /// <summary>原因码 → 本地化短语；空值、None 或未知码返回空串。</summary>
    public static string ReasonLabel(string? reasonCode)
    {
        if (string.IsNullOrWhiteSpace(reasonCode)) return string.Empty;

        var (key, fallback) = reasonCode.Trim() switch
        {
            EnvironmentReasonCodes.SensorNotConfigured =>
                ("EnvReasonSensorNotConfigured", "environment sensor not configured"),
            EnvironmentReasonCodes.SensorDisconnected =>
                ("EnvReasonSensorDisconnected", "environment sensor disconnected"),
            EnvironmentReasonCodes.SensorReadFailed =>
                ("EnvReasonSensorReadFailed", "environment sensor read failed"),
            EnvironmentReasonCodes.SensorInvalid =>
                ("EnvReasonSensorInvalid", "invalid environment sensor data"),
            EnvironmentReasonCodes.OutOfRange =>
                ("EnvReasonOutOfRange", "measured environment out of allowed range"),
            EnvironmentReasonCodes.PartialFallback =>
                ("EnvReasonPartialFallback", "some environment values use defaults"),
            EnvironmentReasonCodes.MockMode =>
                ("EnvReasonMockMode", "simulated environment data"),
            _ => (string.Empty, string.Empty)
        };
        return key.Length == 0 ? string.Empty : Loc.T(key, fallback);
    }

    /// <summary>质量等级枚举 → 本地化文案。</summary>
    public static string QualityLabel(EnvironmentDataQuality quality) => quality switch
    {
        EnvironmentDataQuality.Measured => Loc.T("EnvQualityMeasured", "Sensor measured"),
        EnvironmentDataQuality.Mock => Loc.T("EnvQualityMock", "Simulated"),
        EnvironmentDataQuality.Mixed => Loc.T("EnvQualityMixed", "Mixed sensor and defaults"),
        EnvironmentDataQuality.Default => Loc.T("EnvQualityDefault", "Configured defaults"),
        EnvironmentDataQuality.Invalid => Loc.T("EnvQualityInvalid", "Invalid"),
        _ => Loc.T("EnvQualityInvalid", "Invalid")
    };

    /// <summary>快照里以字符串保存的质量等级 → 本地化文案；空值/未知值返回空串。</summary>
    public static string QualityLabel(string? quality)
        => Enum.TryParse<EnvironmentDataQuality>(quality, ignoreCase: true, out var parsed)
           && Enum.IsDefined(parsed)
            ? QualityLabel(parsed)
            : string.Empty;
}
