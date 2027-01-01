namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 转速换算（对齐老程序 frmTest.bgwReadRPM_Work / GetAverageTestHandP）：
/// <c>RPM = (ushort)(1000 * pulses * 60 / elapsedMs)</c>，其中 elapsedMs 为两次采样间隔
/// （老程序约 2000ms），pulses 为 SDD4040 第一路脉冲计数值（1 脉冲/转）。
/// </summary>
public static class RpmCalculator
{
    /// <summary>老程序后台转速采样周期（ms）。</summary>
    public const int LegacySampleWindowMs = 2000;

    /// <summary>
    /// 按老程序整数截断公式换算转速：<c>(int)(1000L * pulses * 60 / elapsedMs)</c>。
    /// 老程序最终转 UInt16，新记录用 int 避免超过 65535 RPM 时溢出回绕。
    /// </summary>
    public static int ComputeRpm(int pulseCount, long elapsedMs)
    {
        if (pulseCount <= 0 || elapsedMs <= 0) return 0;
        long rpm = 1000L * pulseCount * 60L / elapsedMs;
        return rpm > int.MaxValue ? int.MaxValue : (int)rpm;
    }

    /// <summary>
    /// 应用标定档转速系数 KRpm（老程序默认 1 即原始转速；四舍五入到整数 RPM）。
    /// </summary>
    public static int ApplyCalibration(int rawRpm, double kRpm)
    {
        if (rawRpm <= 0) return 0;
        if (!double.IsFinite(kRpm) || kRpm <= 0) return rawRpm;
        double scaled = rawRpm * kRpm;
        if (scaled >= int.MaxValue) return int.MaxValue;
        return (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
    }
}
