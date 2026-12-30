using Xunit;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 归档/恢复测试会短时间持有数据库维护门闩；单独成集合并禁止与其他集合并行，
/// 避免把并行的门闩测试（DatabaseWriteGateTests）拖到超时，造成与功能无关的红灯。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DatabaseGateSerialCollection
{
    public const string Name = "DatabaseGateSerial";
}