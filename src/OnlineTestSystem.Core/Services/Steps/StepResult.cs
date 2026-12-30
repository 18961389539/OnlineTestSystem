namespace OnlineTestSystem.Core.Services;

/// <summary>测试步骤执行结果。失败时携带给现场看的中止原因。</summary>
public sealed record StepResult(bool Success, string? ErrorMessage = null)
{
    public static StepResult Ok() => new(true);

    public static StepResult Failed(string? errorMessage = null) => new(false, errorMessage);
}
