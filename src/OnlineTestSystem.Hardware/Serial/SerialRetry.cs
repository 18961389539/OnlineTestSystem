namespace OnlineTestSystem.Hardware.Serial;

/// <summary>
/// 幂等读的有界重试。
///
/// RS485 现场干扰很常见：一帧被打断就整次读失败，而测试流程把「读不到」直接判成
/// 产品 NG / 通讯故障，于是操作员反复重测同一台合格品。
/// 只对**只读**命令重试——写命令（切单位、开关通道）重试会改变设备状态，绝不能自动重发。
/// </summary>
internal static class SerialRetry
{
    /// <summary>总尝试次数（1 次原始 + 1 次重试）。再多重试只会让「设备真的断了」的报错来得更晚。</summary>
    private const int MaxAttempts = 2;

    /// <summary>两次尝试之间的间隔，给从站恢复总线的时间。</summary>
    private const int RetryDelayMs = 60;

    public static async Task<T> RetryAsync<T>(Func<Task<T>> operation, CancellationToken ct = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            T value = await operation();

            // null 既可能是引用类型也可能是可空值类型，`is not null` 对两者都成立
            if (value is not null) return value;
            if (ct.IsCancellationRequested) return value;
            if (attempt >= MaxAttempts) return value;

            await Task.Delay(RetryDelayMs, ct);
        }
    }
}
