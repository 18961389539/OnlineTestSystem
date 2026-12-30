using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 电机转速测试步骤（扩展骨架）。
/// <para>
/// 当前版本尚未接入配方参数、限值、采集硬件与界面，因此不会出现在可配置步骤列表中；
/// 后续接入时在 <see cref="TestSteps"/> 注册标识，并扩展配方/数据库/界面，
/// 再在本类内实现采集与判定逻辑，无需修改 <see cref="TestEngine"/> 主流程。
/// </para>
/// </summary>
public sealed class MotorSpeedTestStep : ITestStep
{
    public const string Id = TestSteps.MotorSpeed;

    public string StepId => Id;

    public Task<StepResult> ExecuteAsync(TestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(StepResult.Failed(
            context.L("ErrStepNotConfigured", $"Test step '{StepId}' is not configured in this build - Test Aborted")));
    }
}
