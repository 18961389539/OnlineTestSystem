using OnlineTestSystem.Hardware.Serial;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 串口接收缓冲（事件驱动读取的等待核心）：覆盖字节追加/取走顺序、按数量与换行等待、
/// 超时返回、数据到达唤醒，以及「唤醒后的 TCS 必须摘掉，不能留给下一轮等待空转」。
/// 不依赖物理串口。
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class SerialReceiveBufferTests
{
    private static long DeadlineIn(int ms) => Environment.TickCount64 + ms;

    [Fact]
    public void Append_ThenTakeAll_ReturnsBytesInOrderAndClears()
    {
        var buffer = new SerialReceiveBuffer();
        buffer.Append(new byte[] { 1, 2, 3 });
        buffer.Append(new byte[] { 4, 5 });

        Assert.Equal(5, buffer.Count);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, buffer.TakeAll());
        Assert.Equal(0, buffer.Count);
        Assert.Empty(buffer.TakeAll());
    }

    [Fact]
    public void Append_GrowsBufferBeyondInitialCapacity()
    {
        var buffer = new SerialReceiveBuffer();
        byte[] payload = Enumerable.Range(0, 1024).Select(i => (byte)(i % 251)).ToArray();
        buffer.Append(payload);

        Assert.Equal(1024, buffer.Count);
        Assert.Equal(payload, buffer.TakeAll());
    }

    [Fact]
    public void TakeUpTo_ReturnsPrefixAndClearsTheRest()
    {
        var buffer = new SerialReceiveBuffer();
        buffer.Append(new byte[] { 10, 11, 12, 13, 14 });

        Assert.Equal(new byte[] { 10, 11, 12 }, buffer.TakeUpTo(3));
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void Peek_DoesNotConsume()
    {
        var buffer = new SerialReceiveBuffer();
        buffer.Append(new byte[] { 7, 8, 9 });

        Assert.Equal(new byte[] { 7, 8, 9 }, buffer.Peek(3));
        Assert.Equal(new byte[] { 7 }, buffer.Peek(1));
        Assert.Equal(3, buffer.Count);
    }

    [Fact]
    public async Task WaitForCount_AlreadySatisfied_ReturnsImmediately()
    {
        var buffer = new SerialReceiveBuffer();
        buffer.Append(new byte[] { 1, 2, 3 });

        Assert.True(await buffer.WaitForCountAsync(3, DeadlineIn(1000), CancellationToken.None));
    }

    [Fact]
    public async Task WaitForCount_WakesUpWhenEnoughBytesArrive()
    {
        var buffer = new SerialReceiveBuffer();
        // deadline 故意放很远（本用例只验证「字节不够不放行、够了必唤醒」，
        // 不把机器/线程池繁忙时的调度延迟误判成超时完成）。
        var wait = buffer.WaitForCountAsync(3, DeadlineIn(60_000), CancellationToken.None);

        await Task.Delay(30);
        buffer.Append(new byte[] { 1 });
        await Task.Delay(20);
        // 只来了 1 字节，条件未满足：必须继续等，不能被提前放行。
        Assert.False(wait.IsCompleted);

        buffer.Append(new byte[] { 2, 3 });

        Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer.TakeAll());
    }

    [Fact]
    public async Task WaitForCount_TimesOutWhenBytesNeverArrive()
    {
        var buffer = new SerialReceiveBuffer();
        long started = Environment.TickCount64;

        bool ok = await buffer.WaitForCountAsync(4, DeadlineIn(60), CancellationToken.None);

        Assert.False(ok);
        Assert.True(Environment.TickCount64 - started >= 40);
    }

    [Fact]
    public async Task WaitForCount_PartialBytesReturnFalseAndRemainBuffered()
    {
        // 超时但收到半截：返回 false，已收字节仍在缓冲里，调用方可取走交回上层判失败。
        var buffer = new SerialReceiveBuffer();
        buffer.Append(new byte[] { 1, 2 });

        bool ok = await buffer.WaitForCountAsync(3, DeadlineIn(40), CancellationToken.None);

        Assert.False(ok);
        Assert.Equal(new byte[] { 1, 2 }, buffer.TakeAll());
    }

    [Fact]
    public async Task WaitAfterPreviousWaitCompleted_DoesNotSpinOnStaleSignal()
    {
        // 回归点：Append 唤醒等待方后必须摘掉已完成的 TCS；否则下一轮等待会被上一轮的完成信号立即放行造成空转。
        var buffer = new SerialReceiveBuffer();
        buffer.Append(new byte[] { 1 });
        Assert.True(await buffer.WaitForCountAsync(1, DeadlineIn(1000), CancellationToken.None));
        buffer.TakeAll();

        long started = Environment.TickCount64;
        bool ok = await buffer.WaitForCountAsync(1, DeadlineIn(60), CancellationToken.None);

        Assert.False(ok);
        Assert.True(Environment.TickCount64 - started >= 40);
    }

    [Fact]
    public async Task WaitForNewLine_TrueOnlyAfterLineFeedArrives()
    {
        var buffer = new SerialReceiveBuffer();
        // 同上：deadline 放远，只验证换行符到达才放行。
        var wait = buffer.WaitForNewLineAsync(DeadlineIn(60_000), CancellationToken.None);

        buffer.Append("PRESsure? 1\r"u8);
        await Task.Delay(20);
        Assert.False(wait.IsCompleted);
        Assert.False(buffer.ContainsNewLine());

        buffer.Append("\n"u8);

        Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(buffer.ContainsNewLine());
        Assert.Equal("PRESsure? 1\r\n", System.Text.Encoding.ASCII.GetString(buffer.TakeAll()));
    }

    [Fact]
    public async Task WaitForNewLine_TimesOutOnLineWithoutTerminator()
    {
        var buffer = new SerialReceiveBuffer();
        buffer.Append("001:F:MRMD:-000.137:KPA"u8);

        Assert.False(await buffer.WaitForNewLineAsync(DeadlineIn(40), CancellationToken.None));
        Assert.False(buffer.ContainsNewLine());
        Assert.Equal("001:F:MRMD:-000.137:KPA", System.Text.Encoding.ASCII.GetString(buffer.TakeAll()));
    }

    [Fact]
    public async Task WaitForCount_CancelsPromptly()
    {
        var buffer = new SerialReceiveBuffer();
        using var cts = new CancellationTokenSource(30);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => buffer.WaitForCountAsync(1, DeadlineIn(30_000), cts.Token));
        // 取消令牌 30ms 触发；相对 30s 的截止时间，10s 上限足以证明是取消唤醒而不是等到超时，
        // 同时避免外部杀毒/调度卡顿把「及时取消」误判成失败。
        Assert.True(sw.ElapsedMilliseconds < 10_000, $"cancellation took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task ClosedChannel_ReadRequestsReturnNull_AndDisposeIsSafe()
    {
        // 未打开/已关闭的通道：请求直接返回 null，不碰端口也不抛异常。
        var channel = new SerialPortChannel();
        Assert.False(channel.IsOpen);
        Assert.Null(await channel.SendAndReceiveBytesAsync(new byte[] { 0x01 }, 1));
        Assert.Null(await channel.SendAndReadLineAsync("PRESsure? 1"));
        await channel.DisposeAsync();
    }
}
