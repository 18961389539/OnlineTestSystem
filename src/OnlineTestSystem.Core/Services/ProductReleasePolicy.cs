using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 产品放行统一策略：把测量判定、测试有效性、数据保存、设备状态及条码/模拟/标定门禁
/// 收敛为唯一放行结论。绿灯、PLC 放行信号、MES 合格上传只能依据该结论执行。
/// </summary>
public interface IProductReleasePolicy
{
    ReleaseDecision Evaluate(TestOutcome outcome);
}

/// <summary>
/// 默认放行策略（fail-closed：任何维度不满足正式放行条件都不会给出 Allowed）。
/// </summary>
public sealed class ProductReleasePolicy : IProductReleasePolicy
{
    public ReleaseDecision Evaluate(TestOutcome outcome) => EvaluateDetailed(outcome).Decision;

    public ReleaseEvaluation EvaluateDetailed(TestOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        // 1. 安全与正式性红线：无论其他维度如何，一律禁止放行。
        if (outcome.DeviceStatus != ReleaseDeviceStatus.Normal)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.DeviceNotNormal);
        if (outcome.IsSimulation)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.SimulationTest);
        if (outcome.BarcodeCancelled)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.BarcodeCancelled);
        if (!outcome.BarcodeConfirmed)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.BarcodeNotConfirmed);
        if (outcome.CalibrationExpired && !outcome.AllowExpiredCalibration)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.CalibrationExpired);

        // 2. 测量判定：NG 与未判定都不是合格品，禁止放行（且 NG 永不进入待人工处理自动放行）。
        if (outcome.Measurement == JudgementStatus.Ng)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.MeasurementNg);
        if (outcome.Measurement != JudgementStatus.Ok)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.MeasurementNotJudged);

        // 3. 测试有效性：无效禁止；待复核转「待人工处理」，仍不发出放行信号。
        if (outcome.Validity == TestValidity.Invalid)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.TestInvalid);
        if (outcome.Validity == TestValidity.PendingReview)
            return new(ReleaseDecision.ManualReview, ReleaseReasonCodes.ValidityPendingReview);

        // 4. 数据保存：保存失败与待保存都禁止放行（保存成功才进入候选放行）。
        if (outcome.SaveStatus == DataSaveStatus.Failed)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.SaveFailed);
        if (outcome.SaveStatus != DataSaveStatus.Saved)
            return new(ReleaseDecision.Forbidden, ReleaseReasonCodes.SavePending);

        return new(ReleaseDecision.Allowed, ReleaseReasonCodes.Allowed);
    }

    /// <summary>自定义 <see cref="IProductReleasePolicy"/> 未提供原因码时按同一口径推导兜底说明。</summary>
    public static string ReasonCodeFor(TestOutcome outcome, ReleaseDecision decision)
    {
        if (decision == ReleaseDecision.Allowed) return ReleaseReasonCodes.Allowed;
        return new ProductReleasePolicy().EvaluateDetailed(outcome) is { } fallback
               && fallback.Decision != ReleaseDecision.Allowed
            ? fallback.ReasonCode
            : ReleaseReasonCodes.CustomPolicy;
    }

    /// <summary>标定是否过期：与专业报告口径一致，有效期当天仍可用，次日算过期；未填写有效期不按过期处理。</summary>
    public static bool IsCalibrationExpired(CalibrationProfile? profile, DateTime? today = null)
        => profile?.ValidUntil is DateTime validUntil
           && validUntil.Date < (today ?? DateTime.Today).Date;
}
