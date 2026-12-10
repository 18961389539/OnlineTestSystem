using System.IO;

namespace OnlineTestSystem.Wpf.Tests;

/// <summary>
/// 定位仓库根与源码文件，供"静态检查型"测试使用。
/// <para>
/// 这类测试不跑程序、只读 XAML/源码，是约束"键必须挂上""字面量不许乱写"的唯一手段；
/// 从 <see cref="AppContext.BaseDirectory"/> 向上找解决方案文件定位根目录，
/// 找不到时返回 null，由调用方决定跳过还是失败（脱离仓库运行不应误报）。
/// </para>
/// </summary>
internal static class TestRepoPaths
{
    /// <summary>仓库根目录；测试输出在 tests/…/bin/Debug/net8.0-windows，向上 8 层足够。</summary>
    public static string? RepositoryRoot { get; } = FindRoot();

    /// <summary>src 下所有 XAML（排除 obj/bin 的生成产物）。</summary>
    public static IReadOnlyList<string> XamlFiles()
        => RepositoryRoot is null
            ? Array.Empty<string>()
            : Enumerate("*.xaml");

    /// <summary>src 下所有 C# 源文件（排除 obj/bin）。</summary>
    public static IReadOnlyList<string> SourceFiles()
        => RepositoryRoot is null
            ? Array.Empty<string>()
            : Enumerate("*.cs");

    private static IReadOnlyList<string> Enumerate(string pattern)
    {
        var files = new List<string>();
        var srcRoot = Path.Combine(RepositoryRoot!, "src");
        if (!Directory.Exists(srcRoot)) return files;

        foreach (string file in Directory.EnumerateFiles(srcRoot, pattern, SearchOption.AllDirectories))
        {
            if (IsGenerated(file)) continue;
            files.Add(file);
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static bool IsGenerated(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
           || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static string? FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OnlineTestSystem.slnx"))) return dir.FullName;
        }
        return null;
    }
}
