using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试原始数据归档：大容量采样点以 GZip JSON 保存，数据库仅保存索引与摘要。
/// 写入采用临时文件 + 原子改名，避免断电留下半截归档。
/// </summary>
public sealed class TestRunArchiveStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public TestRunArchiveStore(string? directory = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OnlineTestSystem",
                "TestRuns")
            : directory;
    }

    public string DirectoryPath { get; }

    /// <summary>把完整运行数据写入 GZip 归档，并把归档相对路径/校验和/字节数写回 <see cref="TestRun"/>。</summary>
    public async Task SaveAsync(TestRunData data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Run);
        if (string.IsNullOrWhiteSpace(data.Run.RecId))
            throw new ArgumentException("TestRun.RecId is required.", nameof(data));

        Directory.CreateDirectory(DirectoryPath);
        string fileName = data.Run.RecId + ".json.gz";
        string target = Path.Combine(DirectoryPath, fileName);
        string temp = Path.Combine(DirectoryPath, $".{data.Run.RecId}.{Guid.NewGuid():N}.tmp");

        byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data, JsonOptions));
        await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        await using (var gzip = new GZipStream(file, CompressionLevel.Optimal, leaveOpen: false))
        {
            await gzip.WriteAsync(payload, ct);
        }

        byte[] hash = SHA256.HashData(await File.ReadAllBytesAsync(temp, ct));
        File.Move(temp, target, overwrite: true);

        data.Run.ArchivePath = fileName;
        data.Run.ArchiveSha256 = Convert.ToHexString(hash).ToLowerInvariant();
        data.Run.ArchiveBytes = new FileInfo(target).Length;
    }

    /// <summary>读取归档内容；文件不存在或损坏时返回 null。</summary>
    public async Task<TestRunData?> LoadAsync(string? archivePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(archivePath)) return null;
        string path = Path.IsPathRooted(archivePath)
            ? archivePath
            : Path.Combine(DirectoryPath, archivePath);
        if (!File.Exists(path)) return null;

        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            string json = await reader.ReadToEndAsync(ct);
            return JsonSerializer.Deserialize<TestRunData>(json, JsonOptions);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public long GetTotalBytes()
    {
        if (!Directory.Exists(DirectoryPath)) return 0;
        try
        {
            return Directory.EnumerateFiles(DirectoryPath, "*.json.gz", SearchOption.TopDirectoryOnly)
                .Sum(f => new FileInfo(f).Length);
        }
        catch
        {
            return 0;
        }
    }
}

/// <summary>两次测试原始曲线/步骤稳定性对比的纯计算实现。</summary>
public static class TestRunComparer
{
    public static TestRunComparison Compare(TestRunData a, TestRunData b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        var samplesA = a.Samples.OrderBy(x => x.ElapsedMs).ThenBy(x => x.Sequence).ToList();
        var samplesB = b.Samples.OrderBy(x => x.ElapsedMs).ThenBy(x => x.Sequence).ToList();

        var stepsA = a.Steps.ToDictionary(x => x.Step, StringComparer.OrdinalIgnoreCase);
        var stepsB = b.Steps.ToDictionary(x => x.Step, StringComparer.OrdinalIgnoreCase);
        var stepNames = stepsA.Keys.Concat(stepsB.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var steps = stepNames.Select(step =>
        {
            stepsA.TryGetValue(step, out var sa);
            stepsB.TryGetValue(step, out var sb);
            return new TestStepComparison(
                step,
                sa?.DurationMs,
                sb?.DurationMs,
                sa?.StabilityElapsedMs,
                sb?.StabilityElapsedMs,
                sa?.StabilityMode ?? string.Empty,
                sb?.StabilityMode ?? string.Empty,
                sa?.AbnormalSampleCount ?? 0,
                sb?.AbnormalSampleCount ?? 0);
        }).ToList();

        return new TestRunComparison(
            a.Run.RecId,
            b.Run.RecId,
            a.Run.TestValue,
            b.Run.TestValue,
            a.Run.Sn,
            b.Run.Sn,
            samplesA.Count,
            samplesB.Count,
            samplesA.Count(x => !string.Equals(x.Quality, "Ok", StringComparison.OrdinalIgnoreCase)),
            samplesB.Count(x => !string.Equals(x.Quality, "Ok", StringComparison.OrdinalIgnoreCase)),
            Mean(samplesA, x => x.VoltageV),
            Mean(samplesB, x => x.VoltageV),
            Mean(samplesA, x => x.PowerW),
            Mean(samplesB, x => x.PowerW),
            Mean(samplesA, x => x.VacuumKpa),
            Mean(samplesB, x => x.VacuumKpa),
            MaxDelta(samplesA, samplesB, x => x.VoltageV),
            MaxDelta(samplesA, samplesB, x => x.PowerW),
            MaxDelta(samplesA, samplesB, x => x.VacuumKpa),
            steps);
    }

    private static double? Mean(IReadOnlyList<TestSample> samples, Func<TestSample, double?> selector)
    {
        var values = samples.Select(selector).Where(v => v.HasValue && double.IsFinite(v.Value)).Select(v => v!.Value).ToList();
        return values.Count == 0 ? null : values.Average();
    }

    /// <summary>按步骤与序号对齐后计算指标最大绝对差；对齐不到时按相对进度采样。</summary>
    private static double? MaxDelta(
        IReadOnlyList<TestSample> a,
        IReadOnlyList<TestSample> b,
        Func<TestSample, double?> selector)
    {
        var va = a.Select(selector).Where(v => v.HasValue && double.IsFinite(v.Value)).Select(v => v!.Value).ToList();
        var vb = b.Select(selector).Where(v => v.HasValue && double.IsFinite(v.Value)).Select(v => v!.Value).ToList();
        if (va.Count == 0 || vb.Count == 0) return null;
        double max = 0;
        int count = Math.Max(va.Count, vb.Count);
        for (int i = 0; i < count; i++)
        {
            double x = va[Math.Min(va.Count - 1, (int)Math.Round(i * (va.Count - 1.0) / Math.Max(1, count - 1)))];
            double y = vb[Math.Min(vb.Count - 1, (int)Math.Round(i * (vb.Count - 1.0) / Math.Max(1, count - 1)))];
            max = Math.Max(max, Math.Abs(x - y));
        }
        return max;
    }
}
