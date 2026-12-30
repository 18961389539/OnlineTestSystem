using OnlineTestSystem.Core.Models;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 统一放行策略 <see cref="IProductReleasePolicy"/> 的真值表验收：
/// 四个状态维度（测量判定 / 测试有效性 / 数据保存 / 产品放行）相互独立，只有全部门禁通过才 Allowed。
/// </summary>
public class ProductReleasePolicyTests
{
    private readonly IProductReleasePolicy _policy = new ProductReleasePolicy();

    private static TestOutcome PassingBase() => new()
    {
        Measurement = JudgementStatus.Ok,
        Validity = TestValidity.Valid,
        SaveStatus = DataSaveStatus.Saved,
        DeviceStatus = ReleaseDeviceStatus.Normal,
        BarcodeConfirmed = true,
        IsSimulation = false,
        CalibrationExpired = false,
        AllowExpiredCalibration = false
    };

    [Fact]
    public void TableRow1_OkSavedNormal_AllowsRelease()
    {
        Assert.Equal(ReleaseDecision.Allowed, _policy.Evaluate(PassingBase()));
    }

    [Fact]
    public void TableRow2_OkSaveFailedNormal_ForbidsRelease()
    {
        var outcome = PassingBase() with { SaveStatus = DataSaveStatus.Failed };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));
    }

    [Fact]
    public void TableRow3_OkSavedOutputUnknown_ForbidsRelease()
    {
        var outcome = PassingBase() with { DeviceStatus = ReleaseDeviceStatus.OutputUnknown };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));
    }

    [Fact]
    public void TableRow4_NgSavedNormal_ForbidsRelease()
    {
        // 即使 NG 的测试有效性为「有效」且记录已成功保存，放行仍为禁止。
        var outcome = PassingBase() with { Measurement = JudgementStatus.Ng };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));
        Assert.Equal(ReleaseReasonCodes.MeasurementNg, ((ProductReleasePolicy)_policy).EvaluateDetailed(outcome).ReasonCode);
    }

    [Fact]
    public void TableRow5_OkSavedCalibrationExpiredNotAllowed_ForbidsRelease()
    {
        var outcome = PassingBase() with { CalibrationExpired = true, AllowExpiredCalibration = false };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));

        // 明确配置允许使用过期标定时，过期不再单独阻断（其余维度仍须满足）。
        var allowedExpired = outcome with { AllowExpiredCalibration = true };
        Assert.Equal(ReleaseDecision.Allowed, _policy.Evaluate(allowedExpired));
    }

    [Fact]
    public void TableRow6_SimulationNotSavedNormal_ForbidsRelease()
    {
        var outcome = PassingBase() with
        {
            IsSimulation = true,
            Validity = TestValidity.Invalid,
            SaveStatus = DataSaveStatus.Pending
        };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));
    }

    [Fact]
    public void Simulation_IsForbiddenEvenIfUpstreamWronglyClaimsSaved()
    {
        var outcome = PassingBase() with { IsSimulation = true };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));
    }

    [Theory]
    [InlineData(DataSaveStatus.Pending)]
    [InlineData(DataSaveStatus.Failed)]
    public void UnsavedData_NeverAllowsRelease(DataSaveStatus save)
    {
        Assert.NotEqual(ReleaseDecision.Allowed, _policy.Evaluate(PassingBase() with { SaveStatus = save }));
    }

    [Fact]
    public void BarcodeCancelledOrUnconfirmed_ForbidsRelease()
    {
        Assert.Equal(ReleaseDecision.Forbidden,
            _policy.Evaluate(PassingBase() with { BarcodeCancelled = true, BarcodeConfirmed = false }));
        Assert.Equal(ReleaseDecision.Forbidden,
            _policy.Evaluate(PassingBase() with { BarcodeConfirmed = false }));
    }

    [Fact]
    public void TestValidityDimensions_AreIndependentAndReachManualReview()
    {
        // 待复核 → 待人工处理（依然不是允许放行，不产生绿灯/PLC/MES 放行信号）。
        var pendingReview = _policy.Evaluate(PassingBase() with { Validity = TestValidity.PendingReview });
        Assert.Equal(ReleaseDecision.ManualReview, pendingReview);
        Assert.False(pendingReview.IsReleaseAllowed());

        // 无效 → 禁止放行。
        Assert.Equal(ReleaseDecision.Forbidden,
            _policy.Evaluate(PassingBase() with { Validity = TestValidity.Invalid }));

        // 未判定 → 禁止放行。
        Assert.Equal(ReleaseDecision.Forbidden,
            _policy.Evaluate(PassingBase() with { Measurement = JudgementStatus.NotTested }));
    }

    [Fact]
    public void OutputUnknown_TakesPrecedenceOverPendingReview()
    {
        // 表中「OK / 成功 / 输出未知 / 禁止」优先于待复核。
        var outcome = PassingBase() with
        {
            DeviceStatus = ReleaseDeviceStatus.OutputUnknown,
            Validity = TestValidity.PendingReview
        };
        Assert.Equal(ReleaseDecision.Forbidden, _policy.Evaluate(outcome));
    }

    [Fact]
    public void CalibrationExpiry_UsesInclusiveValidUntilDate()
    {
        var today = new DateTime(2026, 12, 30);
        var profile = new CalibrationProfile { ValidUntil = today };
        Assert.False(ProductReleasePolicy.IsCalibrationExpired(profile, today));

        profile.ValidUntil = today.AddDays(-1);
        Assert.True(ProductReleasePolicy.IsCalibrationExpired(profile, today));

        profile.ValidUntil = null;
        Assert.False(ProductReleasePolicy.IsCalibrationExpired(profile, today));
    }
}
