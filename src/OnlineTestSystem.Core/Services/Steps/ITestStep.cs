using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 可扩展的测试步骤接口。新增测试项目时实现本接口并注册到 <see cref="TestEngine"/>，
/// 不必修改引擎主流程。
/// </summary>
public interface ITestStep
{
    /// <summary>步骤标识，与配方 <see cref="VacuumModelSetting.EffectiveStepOrder"/> 中的标识一致。</summary>
    string StepId { get; }

    /// <summary>
    /// 执行本步骤。返回失败时由引擎统一中止测试并安全复位输出；
    /// 步骤只负责测量、判定并写回 <see cref="TestContext"/>。
    /// </summary>
    Task<StepResult> ExecuteAsync(TestContext context, CancellationToken cancellationToken);
}
