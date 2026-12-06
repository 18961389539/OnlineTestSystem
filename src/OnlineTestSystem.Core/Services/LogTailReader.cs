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

    public static string ReadTail(string path, int maxLines = 300)
    {
        if (!File.Exists(path)) return string.Empty;
        maxLines = Math.Clamp(maxLines, 1, 5000);

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            int window = (int)Math.Min(length, MaxWindowBytes);
            long start = length - window;

            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[window];
            int read = stream.Read(buffer, 0, window);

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

            return string.Join(Environment.NewLine, lines);
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }
}
