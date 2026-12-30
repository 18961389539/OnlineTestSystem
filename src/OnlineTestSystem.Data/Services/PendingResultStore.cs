namespace OnlineTestSystem.Data.Services;

/// <summary>
/// 测试结果待补存队列（需求命名 <c>PendingResultStore</c>）。
/// 实现沿用 <see cref="PendingTestRecordStore"/>：一条记录一个 JSON 文件、文件名即 RecId、
/// 原子落盘、重启后按 RecId 幂等重放。
///
/// 保留旧类名作为兼容入口，避免既有调用方与测试一次性改签名；
/// 新代码应优先依赖本类型，语义上它是「结果补存」而不是「测试记录缓存」。
/// </summary>
public sealed class PendingResultStore : PendingTestRecordStore
{
    public PendingResultStore(string? directory = null) : base(directory)
    {
    }
}