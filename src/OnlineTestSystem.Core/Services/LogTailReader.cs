using System.Text;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 日志尾部读取：不把整份日志载入内存，从文件末尾回读固定窗口。
/// 现场排障通常只关心最近几百行，日志滚到几十 MB 也不该卡住界面。
/// </summary>
public static class LogTailReader
{
    private const int MaxWindowBytes = 512 * 1024;

    public static IReadOnlyList<string> ListLogFiles(string directory)
    {
        if (!Directory.Exists(directory)) return Array.Empty<string>();

        return Directory.EnumerateFiles(directory, "*.log", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTime)
            .ToList();
    }

    /// <summary>
    /// 读取日志尾部。读失败时返回 <c>(空, 原因)</c> 而不是静默返回空串——
    /// 「日志是空的」和「没权限读」在排障时是两件完全不同的事，
    /// 以前两者都返回空串，界面只会显示一片空白。
    /// </summary>
    public static (string Text, string? Error) TryReadTail(string path, int maxLines = 300)
    {
        if (!File.Exists(path)) return (string.Empty, null);
        maxLines = Math.Clamp(maxLines, 1, 5000);

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            int window = (int)Math.Min(length, MaxWindowBytes);
            long start = length - window;

            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[window];

            // FileStream.Read 允许返回「少于请求字节数」（未到文件尾也可以短读）。
            // 只调一次在日志正被 Serilog 写入/滚动时很容易只读到半截，
            // 表现为「日志怎么突然断了」，实际是读取端自己截断的。
            int read = 0;
            while (read < window)
            {
                int n = stream.Read(buffer, read, window - read);
                if (n <= 0) break;
                read += n;
            }

            string text = Encoding.UTF8.GetString(buffer, 0, read);

            // 从中间截断时第一行通常是不完整的，丢掉
            if (start > 0)
            {
                int firstBreak = text.IndexOf('\n');
                if (firstBreak >= 0) text = text[(firstBreak + 1)..];
            }

            var lines = text.Replace("\r\n", "\n").Split('\n');

            // 文件通常以换行结尾，split 后最后一个是空串，先丢掉再按行数截取
            if (lines.Length > 0 && lines[^1].Length == 0)
                lines = lines[..^1];

            if (lines.Length > maxLines)
                lines = lines[^maxLines..];

            return (string.Join(Environment.NewLine, lines), null);
        }
        catch (IOException ex)
        {
            return (string.Empty, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return (string.Empty, ex.Message);
        }
    }

    /// <summary>只关心文本、不关心失败原因的调用方用这个（读失败返回空串）。</summary>
    public static string ReadTail(string path, int maxLines = 300)
        => TryReadTail(path, maxLines).Text;
}
