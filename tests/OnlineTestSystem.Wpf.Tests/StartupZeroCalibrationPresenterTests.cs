using OnlineTestSystem.Core.Services;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 启动零点校准失败提示：界面只能展示本地化的原因与处理建议，
/// 服务返回的英文诊断串（Message）只进日志，不直接拼进告警条。
/// </summary>
[Collection(WpfCollection.Name)]
public class StartupZeroCalibrationPresenterTests(WpfDispatcherFixture ui)
{
    private static readonly StartupZeroCalibrationFailureReason[] AllFailureReasons = Enum
        .GetValues<StartupZeroCalibrationFailureReason>()
        .Where(r => r != StartupZeroCalibrationFailureReason.None)
        .ToArray();

    [Fact]
    public Task OnlyFailuresProduceWarning()
        => ui.RunAsync(() =>
        {
            Assert.Equal(string.Empty, StartupZeroCalibrationPresenter.ToWarning(null));
            Assert.Equal(string.Empty, StartupZeroCalibrationPresenter.ToWarning(
                new StartupZeroCalibrationResult(StartupZeroCalibrationOutcome.Success, "succeeded")));
            Assert.Equal(string.Empty, StartupZeroCalibrationPresenter.ToWarning(
                StartupZeroCalibrationResult.Skipped("skipped")));
            return Task.CompletedTask;
        });

    [Fact]
    public Task EveryFailureReason_IsLocalizedInAllLanguages_AndNeverLeaksEnglishDiagnostics()
        => ui.RunAsync(() =>
        {
            try
            {
                foreach (string language in new[] { "zh-CN", "en-US", "de-DE" })
                {
                    App.ApplyLanguage(language, persist: false);

                    foreach (var reason in AllFailureReasons)
                    {
                        string warning = StartupZeroCalibrationPresenter.ToWarning(BuildFailure(reason));
                        Assert.False(string.IsNullOrWhiteSpace(warning), $"{language}/{reason} missing warning");
                        // 服务返回的 Message（英文诊断串）只进日志，不能原样拼进提示。
                        Assert.DoesNotContain("DETAIL-MARKER", warning);
                        Assert.DoesNotContain("zero command not sent", warning, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("{", warning);
                    }
                }
            }
            finally
            {
                App.ApplyLanguage("zh-CN", persist: false);
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task ChineseWarnings_IncludeChannelAndMeasuredValues()
        => ui.RunAsync(() =>
        {
            try
            {
                App.ApplyLanguage("zh-CN", persist: false);

                string rejected = StartupZeroCalibrationPresenter.ToWarning(
                    StartupZeroCalibrationResult.Failed(
                        StartupZeroCalibrationFailureReason.CylinderRetractRejected, "detail", failedChannel: 4));
                Assert.Contains("Y4", rejected);
                Assert.Contains("未执行清零", rejected);

                string extended = StartupZeroCalibrationPresenter.ToWarning(
                    StartupZeroCalibrationResult.Failed(
                        StartupZeroCalibrationFailureReason.CylinderStillExtended, "detail", failedChannel: 9));
                Assert.Contains("Y9", extended);

                string atmosphere = StartupZeroCalibrationPresenter.ToWarning(
                    StartupZeroCalibrationResult.Failed(
                        StartupZeroCalibrationFailureReason.ChamberNotAtAtmosphere, "detail", meanBeforeKpa: 16.812));
                Assert.Contains("16.812", atmosphere);
                Assert.Contains("大气压", atmosphere);

                string tolerance = StartupZeroCalibrationPresenter.ToWarning(
                    StartupZeroCalibrationResult.Failed(
                        StartupZeroCalibrationFailureReason.VerifyOutOfTolerance, "detail", meanAfterKpa: 0.3));
                Assert.Contains("0.300", tolerance);
            }
            finally
            {
                App.ApplyLanguage("zh-CN", persist: false);
            }

            return Task.CompletedTask;
        });

    private static StartupZeroCalibrationResult BuildFailure(StartupZeroCalibrationFailureReason reason)
    {
        int? channel = reason is StartupZeroCalibrationFailureReason.CylinderRetractRejected
            or StartupZeroCalibrationFailureReason.CylinderStillExtended
            ? 4
            : null;
        double? before = reason is StartupZeroCalibrationFailureReason.ChamberNotAtAtmosphere
            or StartupZeroCalibrationFailureReason.ReadingNotStable
            ? 12.345
            : null;
        double? after = reason == StartupZeroCalibrationFailureReason.VerifyOutOfTolerance ? 0.75 : null;
        return StartupZeroCalibrationResult.Failed(
            reason,
            "DETAIL-MARKER not at atmosphere retract failed zero command failed stabilize",
            before,
            after,
            channel);
    }
}
