using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OnlineTestSystem.Core.Models;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// Journal 目录布局的底层读写：每条运行一个目录（RecId），包含
/// manifest.json（元数据/状态/完整性信息）、result.json（测试主记录）与 raw.json（原始采样数据）。
/// 主流程只通过流式序列化写文件，不创建完整原始 JSON 字符串，也不把 JSON 嵌进另一个 JSON。
/// </summary>
public static class JournalFileStore
{
    public const int CurrentFileVersion = 2;
    public const string ManifestFileName = "manifest.json";
    public const string ResultFileName = "result.json";
    public const string RawFileName = "raw.json";

    public static string ManifestPath(string entryDirectory)
        => Path.Combine(entryDirectory, ManifestFileName);

    public static string ResultPath(string entryDirectory)
        => Path.Combine(entryDirectory, ResultFileName);

    public static string RawPath(string entryDirectory)
        => Path.Combine(entryDirectory, RawFileName);

    public static async Task WriteManifestAsync(
        string entryDirectory, TestRunJournalEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Directory.CreateDirectory(entryDirectory);
        string target = ManifestPath(entryDirectory);
        string temp = TempPath(entryDirectory, "manifest");
        try
        {
            await WriteJsonFileAsync(temp, entry, TestRunJournal.SerializerOptions, ct).ConfigureAwait(false);
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    public static TestRunJournalEntry? TryReadManifest(string entryDirectory)
    {
        string path = ManifestPath(entryDirectory);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<TestRunJournalEntry>(
                File.ReadAllText(path), TestRunJournal.SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 按「写临时 raw → 写临时 result → 校验文件完整 → 提交 ResultPending manifest」顺序落盘。
    /// 任一步失败 manifest 保持原状态（通常是 Running），不会把未完成写成待补存。
    /// </summary>
    public static async Task WriteResultPendingAsync(
        string entryDirectory,
        TestRunJournalEntry manifest,
        TestRecord record,
        TestRunData? runData,
        string? rawJsonString,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(record);

        Directory.CreateDirectory(entryDirectory);
        long rawBytes = 0;
        string? rawSha256 = null;
        if (runData != null)
        {
            (rawBytes, rawSha256) = await WriteRawStreamAsync(entryDirectory, runData, ct).ConfigureAwait(false);
        }
        else if (rawJsonString != null)
        {
            (rawBytes, rawSha256) = await WriteRawStringAsync(entryDirectory, rawJsonString, ct).ConfigureAwait(false);
        }
        else
        {
            TryDeleteFile(RawPath(entryDirectory));
        }

        (long resultBytes, string resultSha256) =
            await WriteResultStreamAsync(entryDirectory, record, ct).ConfigureAwait(false);

        // 确认文件完整：存在且实际字节数与流式写入计数一致。
        string resultPath = ResultPath(entryDirectory);
        if (!File.Exists(resultPath) || new FileInfo(resultPath).Length != resultBytes)
            throw new IOException($"Journal result file integrity check failed for {manifest.RecId}.");
        if (runData != null || rawJsonString != null)
        {
            string rawPath = RawPath(entryDirectory);
            if (!File.Exists(rawPath) || new FileInfo(rawPath).Length != rawBytes)
                throw new IOException($"Journal raw file integrity check failed for {manifest.RecId}.");
        }

        manifest.FileVersion = CurrentFileVersion;
        manifest.State = TestRunJournalState.ResultPending;
        manifest.UpdatedAt = DateTime.Now;
        manifest.ResultBytes = resultBytes;
        manifest.ResultSha256 = resultSha256;
        manifest.RawBytes = rawBytes;
        manifest.RawSha256 = rawSha256;
        manifest.ResultJson = null;
        manifest.RawRunDataJson = null;
        await WriteManifestAsync(entryDirectory, manifest, ct).ConfigureAwait(false);
    }

    /// <summary>从已存在的 JSON 字符串条目写目录布局（兼容旧调用/测试）。</summary>
    public static async Task<string> WritePendingFromJsonAsync(
        string entryDirectory,
        TestRunJournalEntry manifest,
        string? resultJson,
        string? rawJsonString,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Directory.CreateDirectory(entryDirectory);

        long rawBytes = 0;
        string? rawSha256 = null;
        if (rawJsonString != null)
            (rawBytes, rawSha256) = await WriteRawStringAsync(entryDirectory, rawJsonString, ct).ConfigureAwait(false);
        long resultBytes = 0;
        string? resultSha256 = null;
        if (resultJson != null)
            (resultBytes, resultSha256) = await WriteResultStringAsync(entryDirectory, resultJson, ct).ConfigureAwait(false);

        manifest.FileVersion = CurrentFileVersion;
        manifest.State = TestRunJournalState.ResultPending;
        manifest.UpdatedAt = DateTime.Now;
        manifest.ResultBytes = resultBytes;
        manifest.ResultSha256 = resultSha256;
        manifest.RawBytes = rawBytes;
        manifest.RawSha256 = rawSha256;
        manifest.ResultJson = null;
        manifest.RawRunDataJson = null;
        await WriteManifestAsync(entryDirectory, manifest, ct).ConfigureAwait(false);
        return rawJsonString != null ? RawPath(entryDirectory) : ManifestPath(entryDirectory);
    }

    public static async Task<TestRecord?> ReadResultAsync(string resultPath, CancellationToken ct = default)
    {
        if (!File.Exists(resultPath)) return null;
        await using var stream = new FileStream(
            resultPath, FileMode.Open, FileAccess.Read, FileShare.Read, 16384,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await JsonSerializer.DeserializeAsync<TestRecord>(
            stream, TestRunJournal.SerializerOptions, ct).ConfigureAwait(false);
    }

    public static async Task<TestRunData?> ReadRawDataAsync(string rawPath, CancellationToken ct = default)
    {
        if (!File.Exists(rawPath)) return null;
        await using var stream = new FileStream(
            rawPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await JsonSerializer.DeserializeAsync<TestRunData>(
            stream, TestRunArchiveStore.JsonOptions, ct).ConfigureAwait(false);
    }

    /// <summary>校验 manifest 记录的文件大小与 SHA-256；无完整性字段的旧条目跳过校验。</summary>
    public static void VerifyIntegrityOrThrow(string entryDirectory, TestRunJournalEntry manifest)
    {
        VerifyOne(ResultPath(entryDirectory), manifest.ResultBytes, manifest.ResultSha256, "result");
        if (manifest.RawBytes > 0 || !string.IsNullOrEmpty(manifest.RawSha256))
            VerifyOne(RawPath(entryDirectory), manifest.RawBytes, manifest.RawSha256, "raw");
    }

    private static void VerifyOne(string path, long expectedBytes, string? expectedSha256, string kind)
    {
        if (expectedBytes <= 0 && string.IsNullOrEmpty(expectedSha256))
        {
            if (!File.Exists(path))
                throw new InvalidDataException($"Journal {kind} file is missing: {path}");
            return;
        }
        if (!File.Exists(path))
            throw new InvalidDataException($"Journal {kind} file is missing: {path}");
        var info = new FileInfo(path);
        if (expectedBytes > 0 && info.Length != expectedBytes)
            throw new InvalidDataException(
                $"Journal {kind} file size mismatch: expected {expectedBytes}, actual {info.Length}.");
        if (!string.IsNullOrEmpty(expectedSha256))
        {
            using var stream = File.OpenRead(path);
            string actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Journal {kind} file checksum mismatch.");
        }
    }

    private static async Task<(long Bytes, string Sha256)> WriteRawStreamAsync(
        string entryDirectory, TestRunData runData, CancellationToken ct)
    {
        string target = RawPath(entryDirectory);
        string temp = TempPath(entryDirectory, "raw");
        try
        {
            long bytes;
            byte[] hash;
            await using (var file = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var hashing = new HashingWriteStream(file);
                await JsonSerializer.SerializeAsync(
                    hashing, runData, TestRunArchiveStore.JsonOptions, ct).ConfigureAwait(false);
                await hashing.FlushAsync(ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
                bytes = hashing.BytesWritten;
                hash = hashing.GetHash();
            }
            if (new FileInfo(temp).Length != bytes)
                throw new IOException("Journal raw stream byte count mismatch.");
            File.Move(temp, target, overwrite: true);
            return (bytes, Convert.ToHexString(hash).ToLowerInvariant());
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    private static async Task<(long Bytes, string Sha256)> WriteResultStreamAsync(
        string entryDirectory, TestRecord record, CancellationToken ct)
    {
        string target = ResultPath(entryDirectory);
        string temp = TempPath(entryDirectory, "result");
        try
        {
            long bytes;
            byte[] hash;
            await using (var file = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var hashing = new HashingWriteStream(file);
                await JsonSerializer.SerializeAsync(
                    hashing, record, TestRunJournal.SerializerOptions, ct).ConfigureAwait(false);
                await hashing.FlushAsync(ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
                bytes = hashing.BytesWritten;
                hash = hashing.GetHash();
            }
            if (new FileInfo(temp).Length != bytes)
                throw new IOException("Journal result stream byte count mismatch.");
            File.Move(temp, target, overwrite: true);
            return (bytes, Convert.ToHexString(hash).ToLowerInvariant());
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    private static async Task<(long Bytes, string Sha256)> WriteRawStringAsync(
        string entryDirectory, string rawJson, CancellationToken ct)
    {
        string target = RawPath(entryDirectory);
        string temp = TempPath(entryDirectory, "raw");
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(rawJson);
            long bytes;
            byte[] hash;
            await using (var file = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var hashing = new HashingWriteStream(file);
                await hashing.WriteAsync(payload, ct).ConfigureAwait(false);
                await hashing.FlushAsync(ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
                bytes = hashing.BytesWritten;
                hash = hashing.GetHash();
            }
            if (new FileInfo(temp).Length != bytes)
                throw new IOException("Journal raw file byte count mismatch.");
            File.Move(temp, target, overwrite: true);
            return (bytes, Convert.ToHexString(hash).ToLowerInvariant());
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    private static async Task<(long Bytes, string Sha256)> WriteResultStringAsync(
        string entryDirectory, string resultJson, CancellationToken ct)
    {
        string target = ResultPath(entryDirectory);
        string temp = TempPath(entryDirectory, "result");
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes(resultJson);
            long bytes;
            byte[] hash;
            await using (var file = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var hashing = new HashingWriteStream(file);
                await hashing.WriteAsync(payload, ct).ConfigureAwait(false);
                await hashing.FlushAsync(ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
                bytes = hashing.BytesWritten;
                hash = hashing.GetHash();
            }
            if (new FileInfo(temp).Length != bytes)
                throw new IOException("Journal result file byte count mismatch.");
            File.Move(temp, target, overwrite: true);
            return (bytes, Convert.ToHexString(hash).ToLowerInvariant());
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    private static async Task WriteJsonFileAsync(
        string tempPath, object value, JsonSerializerOptions options, CancellationToken ct)
    {
        await using var file = new FileStream(
            tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16384,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await JsonSerializer.SerializeAsync(file, value, value.GetType(), options, ct).ConfigureAwait(false);
        await file.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string TempPath(string entryDirectory, string kind)
        => Path.Combine(entryDirectory, $".{kind}.{Guid.NewGuid():N}.tmp");

    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 临时文件清理失败不覆盖原始异常/不影响主流程。
        }
    }

    public static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // 被占用时留待下次清理。
        }
    }

    /// <summary>写通路上的字节计数与 SHA-256 包装，避免另开一遍读回计算。</summary>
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

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            BytesWritten += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(new ReadOnlyMemory<byte>(buffer, offset, count), cancellationToken).AsTask();

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing) _hash.Dispose();
            _disposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
