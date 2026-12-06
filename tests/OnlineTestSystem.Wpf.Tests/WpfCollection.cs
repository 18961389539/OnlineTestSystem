namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 所有 WPF 测试共享同一个 STA Dispatcher 与 Application 实例。
/// 一个 AppDomain 只能有一个 Application，两个测试类各自建夹具会互相顶掉。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfCollection : ICollectionFixture<WpfDispatcherFixture>
{
    public const string Name = "Wpf";
}
