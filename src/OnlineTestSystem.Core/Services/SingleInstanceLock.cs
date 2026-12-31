using System.Text;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 基于数据根目录锁文件的进程级单实例锁：文件以 FileShare.None 独占打开，
/// 跨 Windows 会话生效；进程异常退出时由操作系统自动释放句柄，不会留下死锁。
/// </summary>
public sealed class SingleInstanceLock : IDisposable
{
    private FileStream? _stream;

    private SingleInstanceLock(FileStream stream)
    {
        _stream = stream;
    }

    /// <summary>在 timeout 内尝试获取锁；超时返回 null。</summary>
    public static SingleInstanceLock? TryAcquire(string lockPath, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(lockPath))
            throw new ArgumentException("Lock path is required.", nameof(lockPath));
        if (timeout < TimeSpan.Zero)
            timeout = TimeSpan.Zero;

        string fullPath = Path.GetFullPath(lockPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var stream = new FileStream(
                    fullPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    64, FileOptions.None);
                try
                {
                    stream.SetLength(0);
                    byte[] payload = Encoding.UTF8.GetBytes(
                        $"pid={Environment.ProcessId};started={DateTimeOffset.Now:O}");
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
                return new SingleInstanceLock(stream);
            }
            catch (IOException) when (elapsed.Elapsed < timeout)
            {
                Thread.Sleep(100);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
    }
}
