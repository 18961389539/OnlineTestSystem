namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 配方 / 工位配置不满足测试前置条件。
/// <para>
/// 两个属性面向不同读者：<see cref="Exception.Message"/> 保持英文技术描述，
/// 用于日志、排障和单元测试断言；<see cref="Code"/> 是界面本地化要用的资源键，
/// <see cref="Args"/> 是它的占位参数。
/// 界面一律通过 <c>ConfigErrorText.Describe(ex)</c> 取文案，不要直接拼 Message，
/// 否则中文 / 德文界面会冒出一长串英文。
/// </para>
/// </summary>
public sealed class TestConfigurationException : InvalidOperationException
{
    public TestConfigurationException(string message) : base(message)
    {
    }

    public TestConfigurationException(string code, string message, params object[] args) : base(message)
    {
        Code = code;
        Args = args;
    }

    /// <summary>本地化资源键；为 null 表示该抛出点只有英文描述（旧调用点）。</summary>
    public string? Code { get; }

    /// <summary>本地化文案的占位参数。</summary>
    public object[] Args { get; } = Array.Empty<object>();
}

/// <summary>
/// 硬件未回到可确认的安全状态。<see cref="Code"/> 的用法同 <see cref="TestConfigurationException"/>。
/// </summary>
public sealed class HardwareSafetyException : InvalidOperationException
{
    public HardwareSafetyException(string message) : base(message)
    {
    }

    public HardwareSafetyException(string code, string message, params object[] args) : base(message)
    {
        Code = code;
        Args = args;
    }

    public string? Code { get; }

    public object[] Args { get; } = Array.Empty<object>();
}
