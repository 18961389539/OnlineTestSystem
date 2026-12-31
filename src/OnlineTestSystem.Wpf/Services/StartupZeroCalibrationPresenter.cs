using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Wpf.Services;

/// <summary>
/// 把启动零点校准的结构化失败原因翻译成操作员可读的本地化提示。
/// <para>
/// 服务返回的英文 <see cref="StartupZeroCalibrationResult.Message"/> 只进日志；
/// 界面按 <see cref="StartupZeroCalibrationResult.FailureReason"/> 取三语资源，
/// 不在中文/德文界面里夹杂英文诊断串，同时保留"为什么没校准 + 下一步怎么做"。
/// </para>
/// </summary>
public static class StartupZeroCalibrationPresenter
{
    /// <summary>非失败（成功/跳过/空）返回空串，表示不需要显示告警条。</summary>
    public static string ToWarning(StartupZeroCalibrationResult? result)
    {
        if (result is null || result.Outcome != StartupZeroCalibrationOutcome.Failed)
            return string.Empty;

        return result.FailureReason switch
        {
            StartupZeroCalibrationFailureReason.CylinderRetractRejected when result.FailedChannel is int rejected =>
                Loc.F("MsgStartupZeroCylinderRetractFailed",
                    "Startup zero calibration incomplete: hole-blocking cylinder Y{0} failed to retract; zeroing was not performed. Check the pneumatic path and IO card, then restart the program or calibrate manually.",
                    rejected),
            StartupZeroCalibrationFailureReason.CylinderStillExtended when result.FailedChannel is int extended =>
                Loc.F("MsgStartupZeroCylinderStillExtended",
                    "Startup zero calibration incomplete: hole-blocking cylinder Y{0} is still extended; zeroing was not performed. Check the pneumatic path and IO card, then restart the program or calibrate manually.",
                    extended),
            StartupZeroCalibrationFailureReason.PressureReadFailed =>
                Loc.T("MsgStartupZeroPressureReadFailed",
                    "Startup zero calibration incomplete: failed to read the pressure gauge; zeroing was not performed. Check the pressure gauge connection and restart the program."),
            StartupZeroCalibrationFailureReason.ReadingNotStable =>
                Loc.T("MsgStartupZeroReadingNotStable",
                    "Startup zero calibration incomplete: the pressure reading did not stabilize; zeroing was not performed. Check the pneumatic path and pressure gauge, then restart the program."),
            StartupZeroCalibrationFailureReason.ChamberNotAtAtmosphere when result.MeanBeforeKpa is double mean =>
                Loc.F("MsgStartupZeroNotAtmosphere",
                    "Startup zero calibration incomplete: chamber pressure is not at atmosphere (about {0:F3} kPa); zeroing was not performed. Check whether vacuum remains or a port is blocked, then restart the program or calibrate manually.",
                    mean),
            StartupZeroCalibrationFailureReason.ZeroCommandFailed =>
                Loc.T("MsgStartupZeroZeroCommandFailed",
                    "Startup zero calibration incomplete: the pressure gauge zero command failed. Check the gauge status and restart the program."),
            StartupZeroCalibrationFailureReason.VerifyReadFailed =>
                Loc.T("MsgStartupZeroVerifyReadFailed",
                    "Startup zero calibration incomplete: failed to read back pressure after zeroing. Check the pressure gauge connection and restart the program."),
            StartupZeroCalibrationFailureReason.VerifyOutOfTolerance when result.MeanAfterKpa is double after =>
                Loc.F("MsgStartupZeroVerifyOutOfTolerance",
                    "Startup zero calibration incomplete: read-back after zeroing is still {0:F3} kPa, outside the allowed tolerance. Check the gauge and pneumatic path, then calibrate manually.",
                    after),
            StartupZeroCalibrationFailureReason.UnexpectedError =>
                Loc.T("MsgStartupZeroUnexpectedError",
                    "Startup zero calibration incomplete: an unexpected error occurred (see the runtime log for details). Check the equipment, then restart the program or calibrate manually."),
            _ =>
                Loc.T("MsgStartupZeroFailedFallback",
                    "Startup zero calibration failed. Check the cylinders, pneumatic path and pressure gauge, then restart the program or calibrate manually.")
        };
    }
}
