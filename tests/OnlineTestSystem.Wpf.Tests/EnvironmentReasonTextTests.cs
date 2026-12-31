using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Wpf.Services;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 环境替代原因码只用于快照/日志/诊断；界面必须经 <see cref="EnvironmentReasonText"/> 映射为本地化短语，
/// 不能把 SensorNotConfigured 这类内部英文码或枚举名直接显示给操作员。
/// </summary>
[Collection(WpfCollection.Name)]
public class EnvironmentReasonTextTests(WpfDispatcherFixture ui)
{
    private static readonly string[] AllReasonCodes =
    [
        EnvironmentReasonCodes.SensorNotConfigured,
        EnvironmentReasonCodes.SensorDisconnected,
        EnvironmentReasonCodes.SensorReadFailed,
        EnvironmentReasonCodes.SensorInvalid,
        EnvironmentReasonCodes.OutOfRange,
        EnvironmentReasonCodes.PartialFallback,
        EnvironmentReasonCodes.MockMode
    ];

    [Fact]
    public Task EveryReasonCode_HasLocalizedLabel_InAllLanguages_AndNeverLeaksRawCode()
        => ui.RunAsync(() =>
        {
            try
            {
                foreach (string language in new[] { "zh-CN", "en-US", "de-DE" })
                {
                    App.ApplyLanguage(language, persist: false);

                    foreach (string code in AllReasonCodes)
                    {
                        string label = EnvironmentReasonText.ReasonLabel(code);
                        Assert.False(string.IsNullOrWhiteSpace(label), $"{language}/{code} missing label");
                        Assert.NotEqual(code, label);
                        Assert.DoesNotContain(code, label, StringComparison.OrdinalIgnoreCase);

                        string hint = EnvironmentReasonText.ForFallbackHint(code, EnvironmentDataQuality.Default);
                        Assert.False(string.IsNullOrWhiteSpace(hint));
                        Assert.DoesNotContain(code, hint, StringComparison.OrdinalIgnoreCase);
                    }

                    // 未来新增/未知原因码不能原样外露：原因短语为空，主界面回退到质量等级文案。
                    Assert.Equal(string.Empty, EnvironmentReasonText.ReasonLabel("SomeFutureInternalCode"));
                    string fallback = EnvironmentReasonText.ForFallbackHint(
                        "SomeFutureInternalCode", EnvironmentDataQuality.Default);
                    Assert.False(string.IsNullOrWhiteSpace(fallback));
                    Assert.DoesNotContain("SomeFuture", fallback, StringComparison.OrdinalIgnoreCase);
                    Assert.Equal(EnvironmentReasonText.QualityLabel(EnvironmentDataQuality.Default), fallback);
                }
            }
            finally
            {
                App.ApplyLanguage("zh-CN", persist: false);
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task SensorNotConfigured_RendersOperatorFriendlyChineseText()
        => ui.RunAsync(() =>
        {
            try
            {
                App.ApplyLanguage("zh-CN", persist: false);

                Assert.Equal("未配置环境传感器", EnvironmentReasonText.ForFallbackHint(
                    EnvironmentReasonCodes.SensorNotConfigured, EnvironmentDataQuality.Default));
                Assert.Equal("配置默认值 · 未配置环境传感器", EnvironmentReasonText.ForQualityDisplay(
                    nameof(EnvironmentDataQuality.Default), EnvironmentReasonCodes.SensorNotConfigured));

                // 空原因 / 未知质量名都不能退回内部枚举名或英文码。
                Assert.Equal("配置默认值", EnvironmentReasonText.ForQualityDisplay("Default", ""));
                Assert.Equal("未配置环境传感器", EnvironmentReasonText.ForQualityDisplay(
                    "NotARealQuality", EnvironmentReasonCodes.SensorNotConfigured));
                Assert.Equal("数据无效", EnvironmentReasonText.ForFallbackHint("", EnvironmentDataQuality.Invalid));
                Assert.Equal(string.Empty, EnvironmentReasonText.ForQualityDisplay("NotARealQuality", "UnknownCode"));
                Assert.Equal(string.Empty, EnvironmentReasonText.ForQualityDisplay(null, null));
            }
            finally
            {
                App.ApplyLanguage("zh-CN", persist: false);
            }

            return Task.CompletedTask;
        });
}
