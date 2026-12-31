using Xunit;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 依赖真实墙钟节拍/超时/性能目标的用例集合。
/// <para>
/// 这些用例验证的是「退避 1s→2s」「取消要及时」「增量分析 &lt;100ms」「轮询节拍」这类真实时间行为；
/// 全量并行跑时几十个测试集合同时抢 4 个逻辑核，Task.Delay 与续体可能被拖慢几十倍，
/// 让带墙钟断言的用例随机变红（与功能无关）。
/// </para>
/// <para>
/// xUnit 会先把可并行集合跑完，再串行执行本集合，因此这些用例在无争用环境下运行，
/// 其余功能测试保持默认并行。新增依赖真实时间的用例请挂到本集合，不要靠放大超时掩盖抖动。
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingSensitiveCollection
{
    public const string Name = "TimingSensitive";
}
