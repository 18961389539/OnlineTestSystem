using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 统一标定系数解析（旧版 AirPerformanceTestSystem 口径）：
/// 当前系统只有一套标定系数，不再区分 Amend3a / Amend3b 两档，也不按 150 V 分界选档。
/// 电压只作为快照信息记录（试验电压 / 启动实测电压），不参与系数选择。
/// </summary>
public static class CalibrationProfileResolver
{
    /// <summary>校验并生成随快照冻结的标定选择信息。</summary>
    public static CalibrationSelection Resolve(
        CalibrationProfile profile,
        double? measuredVoltage = null,
        double referenceVoltage = 0)
    {
        ArgumentNullException.ThrowIfNull(profile);
        Validate(profile);
        return new CalibrationSelection(
            ProfileKey: profile.ProfileKey,
            SelectionReason: CalibrationSelectionReasons.SingleProfile,
            ReferenceVoltage: referenceVoltage,
            MeasuredVoltage: NormalizeMeasuredVoltage(measuredVoltage),
            CalibrationVersion: BuildVersion(profile));
    }

    /// <summary>统一标定系数校验：所有系数、标准电压必须为有限正数，孔径系数 JSON 必须合法。</summary>
    public static void Validate(CalibrationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (!CalibrationHoleFactors.TryParse(profile.HoleFactorsJson, out _, out string? holeError))
        {
            throw new TestConfigurationException(
                ConfigErrorCodes.CalibrationCoefficient,
                $"Calibration profile '{profile.ProfileKey}' has invalid hole factors: {holeError}",
                profile.ProfileKey, nameof(profile.HoleFactorsJson));
        }

        foreach (var (name, value) in new[]
                 {
                     (nameof(profile.KP2), profile.KP2),
                     (nameof(profile.KEta), profile.KEta),
                     (nameof(profile.KOpenQ), profile.KOpenQ),
                     (nameof(profile.KOpenCur), profile.KOpenCur),
                     (nameof(profile.KOpenPow), profile.KOpenPow),
                     (nameof(profile.KShutH), profile.KShutH),
                     (nameof(profile.KRpm), profile.KRpm),
                     (nameof(profile.StandardVoltage), profile.StandardVoltage)
                 })
        {
            if (!double.IsFinite(value) || value <= 0)
                throw new TestConfigurationException(
                    ConfigErrorCodes.CalibrationCoefficient,
                    $"Calibration profile '{profile.ProfileKey}' has an invalid {name}.",
                    profile.ProfileKey, name);
        }
    }

    /// <summary>
    /// 标定版本指纹：由各修正系数、标准电压与孔径系数表生成。系数任意改动都会改变版本，
    /// 历史记录据此判断当时用的是哪套系数。
    /// </summary>
    public static string BuildVersion(CalibrationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string holeFactors = CalibrationHoleFactors.IsValidJson(profile.HoleFactorsJson)
            ? CalibrationHoleFactors.Serialize(CalibrationHoleFactors.ParseOrEmpty(profile.HoleFactorsJson))
            : (profile.HoleFactorsJson ?? string.Empty);
        string canonical = string.Create(CultureInfo.InvariantCulture,
            $"{profile.ProfileKey}|{profile.KP2:R}|{profile.KEta:R}|{profile.KOpenQ:R}|{profile.KOpenCur:R}|{profile.KOpenPow:R}|{profile.KShutH:R}|{profile.KRpm:R}|{profile.StandardVoltage:R}|{holeFactors}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "v1-" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static double? NormalizeMeasuredVoltage(double? voltage)
        => voltage is double v && double.IsFinite(v) && v > 0 ? v : null;
}
