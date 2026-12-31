using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 测试原始数据归档：大容量采样点以 GZip JSON 保存，数据库仅保存索引与摘要。
/// 写入采用临时文件 + 原子改名，避免断电留下半截归档；
/// 压缩级别用 Fastest、校验和在写盘流上边写边算（IncrementalHash），不再把整份归档读回内存二次求哈希。
/// </summary>
public sealed class TestRunArchiveStore
{
    /// <summary>归档与 Journal 原始数据快照共用的序列化选项（含非有限浮点字面量，如 NaN）。</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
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
    public Task SaveAsync(TestRunData data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        string json = JsonSerializer.Serialize(data, JsonOptions);
        return SaveJsonAsync(data, json, ct);
    }

    /// <summary>
    /// 写入已序列化好的运行数据 JSON：避免重复序列化（后台队列直接复用 Journal 里的原始数据快照）。
    /// 压缩输出在写盘通路上同步累计 SHA256，写完后只做原子改名，不再读回文件。
    /// </summary>
    public async Task SaveJsonAsync(TestRunData data, string rawJson, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Run);
        ArgumentException.ThrowIfNullOrEmpty(rawJson);
        if (string.IsNullOrWhiteSpace(data.Run.RecId))
            throw new ArgumentException("TestRun.RecId is required.", nameof(data));

        Directory.CreateDirectory(DirectoryPath);
        string fileName = data.Run.RecId + ".json.gz";
        string target = Path.Combine(DirectoryPath, fileName);
        string temp = Path.Combine(DirectoryPath, $".{data.Run.RecId}.{Guid.NewGuid():N}.tmp");

        byte[] hash;
        long archivedBytes;
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(rawJson);
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var hashing = new HashingWriteStream(file))
            {
                await using (var gzip = new GZipStream(hashing, CompressionLevel.Fastest, leaveOpen: true))
                {
                    await gzip.WriteAsync(payload, ct);
                }
                await hashing.FlushAsync(ct);
                hash = hashing.GetHash();
                archivedBytes = hashing.BytesWritten;
            }
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        data.Run.ArchivePath = fileName;
        data.Run.ArchiveSha256 = Convert.ToHexString(hash).ToLowerInvariant();
        data.Run.ArchiveBytes = archivedBytes;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 临时文件清理失败不覆盖原始异常
        }
    }

    /// <summary>
    /// 从已经落盘的 raw.json 流式生成压缩归档（边读边压缩边算 SHA-256，不把整份 JSON 读进内存/字符串）。
    /// 并把归档相对路径/校验和/字节数写回 <see cref="TestRun"/>。
    /// </summary>
    public async Task SaveRawFileAsync(TestRunData data, string rawJsonPath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Run);
        if (string.IsNullOrWhiteSpace(data.Run.RecId))
            throw new ArgumentException("TestRun.RecId is required.", nameof(data));
        if (!File.Exists(rawJsonPath))
            throw new FileNotFoundException("Raw data file does not exist.", rawJsonPath);

        Directory.CreateDirectory(DirectoryPath);
        string fileName = data.Run.RecId + ".json.gz";
        string target = Path.Combine(DirectoryPath, fileName);
        string temp = Path.Combine(DirectoryPath, $".{data.Run.RecId}.{Guid.NewGuid():N}.tmp");

        byte[] hash;
        long archivedBytes;
        try
        {
            await using var source = new FileStream(
                rawJsonPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (var file = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            using (var hashing = new HashingWriteStream(file))
            {
                await using (var gzip = new GZipStream(hashing, CompressionLevel.Fastest, leaveOpen: true))
                {
                    await source.CopyToAsync(gzip, 65536, ct);
                }
                await hashing.FlushAsync(ct);
                hash = hashing.GetHash();
                archivedBytes = hashing.BytesWritten;
            }
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        data.Run.ArchivePath = fileName;
        data.Run.ArchiveSha256 = Convert.ToHexString(hash).ToLowerInvariant();
        data.Run.ArchiveBytes = archivedBytes;
    }

    /// <summary>写通路上的哈希包装：每个字节既写入底层文件、也喂给 IncrementalHash。</summary>
    private sealed class HashingWriteStream(Stream inner) : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private bool _disposed;

        public long BytesWritten { get; private set; }

        public byte[] GetHash() => _hash.GetHashAndReset();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position
        {
            get => BytesWritten;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _hash.AppendData(buffer, offset, count);
            inner.Write(buffer, offset, count);
            BytesWritten += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _hash.AppendData(buffer);
            inner.Write(buffer);
            BytesWritten += buffer.Length;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, cancellationToken);
            BytesWritten += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing) _hash.Dispose();
            }
            base.Dispose(disposing);
        }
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
