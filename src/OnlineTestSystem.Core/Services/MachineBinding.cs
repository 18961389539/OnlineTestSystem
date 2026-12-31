using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 机器码生成：读取 Windows 安装 GUID 与系统盘卷序列号，SHA-256 摘要后格式化为
/// XXXX-XXXX-XXXX-XXXX-XXXX（80 bit）。不依赖网卡等易变硬件，重装系统/克隆系统后会变化。
/// </summary>
public static class MachineCodeProvider
{
    private const int MachineCodeBytes = 10;

    public static string GetLocalMachineCode()
    {
        try
        {
            string guid = ReadMachineGuid();
            string volume = ReadSystemVolumeSerial();
            if (!string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(volume))
                return ComputeMachineCode(guid, volume);
        }
        catch
        {
            // 注册表/磁盘序列读取失败时退回备用标识，保证仍能返回机器码而不是启动崩溃。
        }

        return ComputeMachineCode(
            "FALLBACK:" + Environment.MachineName,
            "SYSTEM:" + Environment.SystemDirectory);
    }

    /// <summary>纯计算入口（供测试与离线发证工具复用）。</summary>
    public static string ComputeMachineCode(string machineGuid, string volumeSerial)
    {
        string identity = $"{(machineGuid ?? string.Empty).Trim().ToUpperInvariant()}|" +
                          $"{(volumeSerial ?? string.Empty).Trim().ToUpperInvariant()}|OTS-MACHINE-V1";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        string hex = Convert.ToHexString(hash.AsSpan(0, MachineCodeBytes));
        var sb = new StringBuilder(hex.Length + 4);
        for (int i = 0; i < hex.Length; i += 4)
        {
            if (i > 0) sb.Append('-');
            sb.Append(hex, i, 4);
        }
        return sb.ToString();
    }

    public static string NormalizeMachineCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        }
        return sb.ToString();
    }

    public static bool MachineCodesEqual(string? left, string? right)
    {
        string a = NormalizeMachineCode(left);
        string b = NormalizeMachineCode(right);
        return a.Length > 0 && string.Equals(a, b, StringComparison.Ordinal);
    }

    /// <summary>把去掉分隔符/小写的机器码重新排版为 XXXX-XXXX-...，便于展示与排错。</summary>
    public static string CanonicalizeMachineCode(string? value)
    {
        string normalized = NormalizeMachineCode(value);
        if (normalized.Length == 0) return string.Empty;
        var sb = new StringBuilder(normalized.Length + normalized.Length / 4);
        for (int i = 0; i < normalized.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append('-');
            sb.Append(normalized[i]);
        }
        return sb.ToString();
    }

    private static string ReadMachineGuid()
    {
        if (!OperatingSystem.IsWindows()) return string.Empty;
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", writable: false);
        return key?.GetValue("MachineGuid") as string ?? string.Empty;
    }

    private static string ReadSystemVolumeSerial()
    {
        if (!OperatingSystem.IsWindows()) return string.Empty;
        string root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        if (GetVolumeInformation(
                root,
                null,
                0,
                out uint serial,
                out _,
                out _,
                null,
                0))
        {
            return serial.ToString("X8", CultureInfo.InvariantCulture);
        }
        return string.Empty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(
        string rootPathName,
        StringBuilder? volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer,
        int fileSystemNameSize);
}

/// <summary>授权载荷：明文 JSON 仅存在于 base64 字段中，由发证方签名保护完整性。</summary>
public sealed record MachineLicensePayload
{
    public int Version { get; init; } = 1;
    public string MachineCode { get; init; } = string.Empty;
    public string Holder { get; init; } = string.Empty;
    public string LicenseId { get; init; } = string.Empty;
    public DateOnly IssuedAt { get; init; }
    public DateOnly? ExpiresAt { get; init; }
}

public sealed record MachineLicenseValidationResult(
    bool IsValid,
    string ReasonCode,
    string Message,
    MachineLicensePayload? Payload = null)
{
    public const string Ok = "Ok";
    public const string Missing = "Missing";
    public const string Malformed = "Malformed";
    public const string InvalidSignature = "InvalidSignature";
    public const string MachineMismatch = "MachineMismatch";
    public const string Expired = "Expired";
    public const string UnsupportedVersion = "UnsupportedVersion";
}

/// <summary>离线签名授权文件（license.json）的签发与校验。</summary>
public static class MachineLicenseCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public const int CurrentVersion = 1;

    public static string CreateSignedLicense(MachineLicensePayload payload, ECDsa signingKey)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(signingKey);
        if (payload.Version != CurrentVersion)
            throw new ArgumentException($"Unsupported license version: {payload.Version}", nameof(payload));
        if (string.IsNullOrWhiteSpace(payload.MachineCode))
            throw new ArgumentException("Machine code is required.", nameof(payload));

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        byte[] signature = signingKey.SignData(payloadBytes, HashAlgorithmName.SHA256);
        var envelope = new Envelope(
            Convert.ToBase64String(payloadBytes),
            Convert.ToBase64String(signature));
        return JsonSerializer.Serialize(envelope, JsonOptions);
    }

    public static MachineLicenseValidationResult Verify(
        string? licenseJson,
        string? currentMachineCode,
        string publicKeyPem,
        DateOnly? today = null)
    {
        if (string.IsNullOrWhiteSpace(licenseJson))
            return Invalid(MachineLicenseValidationResult.Missing, "License file is missing or empty.");
        if (string.IsNullOrWhiteSpace(publicKeyPem))
            return Invalid(MachineLicenseValidationResult.Malformed, "Embedded public key is not configured.");

        Envelope? envelope;
        byte[] payloadBytes;
        byte[] signature;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(licenseJson, JsonOptions);
            if (envelope is null || string.IsNullOrWhiteSpace(envelope.Payload) || string.IsNullOrWhiteSpace(envelope.Signature))
                return Invalid(MachineLicenseValidationResult.Malformed, "License JSON structure is invalid.");
            payloadBytes = Convert.FromBase64String(envelope.Payload);
            signature = Convert.FromBase64String(envelope.Signature);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return Invalid(MachineLicenseValidationResult.Malformed, "License file is not valid JSON/base64.");
        }

        try
        {
            using ECDsa verifier = ECDsa.Create();
            verifier.ImportFromPem(publicKeyPem);
            if (!verifier.VerifyData(payloadBytes, signature, HashAlgorithmName.SHA256))
                return Invalid(MachineLicenseValidationResult.InvalidSignature, "License signature verification failed.");
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return Invalid(MachineLicenseValidationResult.InvalidSignature, "License signature could not be verified.");
        }

        MachineLicensePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<MachineLicensePayload>(payloadBytes, JsonOptions);
        }
        catch (JsonException)
        {
            return Invalid(MachineLicenseValidationResult.Malformed, "License payload is invalid.");
        }

        if (payload is null)
            return Invalid(MachineLicenseValidationResult.Malformed, "License payload is empty.");
        if (payload.Version != CurrentVersion)
            return Invalid(MachineLicenseValidationResult.UnsupportedVersion, $"Unsupported license version {payload.Version}.");
        if (!MachineCodeProvider.MachineCodesEqual(payload.MachineCode, currentMachineCode))
            return Invalid(MachineLicenseValidationResult.MachineMismatch,
                $"License is bound to {payload.MachineCode}, current machine is {currentMachineCode}.", payload);

        DateOnly issued = today ?? DateOnly.FromDateTime(DateTime.Now);
        if (payload.ExpiresAt is { } expires && expires < issued)
            return Invalid(MachineLicenseValidationResult.Expired,
                $"License expired on {expires:yyyy-MM-dd}.", payload);

        return new MachineLicenseValidationResult(
            true,
            MachineLicenseValidationResult.Ok,
            $"License valid for {payload.MachineCode}.",
            payload);
    }

    private static MachineLicenseValidationResult Invalid(string reason, string message, MachineLicensePayload? payload = null)
        => new(false, reason, message, payload);

    private sealed record Envelope(string Payload, string Signature);
}

/// <summary>
/// 内嵌公钥与默认授权校验入口。私钥只保存在发证方本地（不入库、不随程序分发）。
/// </summary>
public static class MachineBindingVerifier
{
    /// <summary>当前发布版本使用的 ECDSA P-256 公钥（与 .workbuddy/machine-binding/private-key.pem 配对）。</summary>
    public const string PublicKeyPem = """
-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAETNGj3CU1bSIaJAeoU0hLNvl1fXI5
I5/88350gFCP98MqDr3fZj3qAv/Iuv8LTsbuF6sbxoaHTNsB67i3Ghvmlw==
-----END PUBLIC KEY-----
""";

    public const string DefaultLicenseFileName = "license.json";

    /// <summary>按给定授权文件路径校验当前电脑；文件不存在返回 Missing。</summary>
    public static MachineLicenseValidationResult VerifyFile(string licensePath, string? machineCode = null)
    {
        string code = machineCode ?? MachineCodeProvider.GetLocalMachineCode();
        if (string.IsNullOrWhiteSpace(licensePath) || !File.Exists(licensePath))
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.Missing,
                "License file is missing.",
                new MachineLicensePayload { MachineCode = code });

        try
        {
            string json = File.ReadAllText(licensePath, Encoding.UTF8);
            return MachineLicenseCodec.Verify(json, code, PublicKeyPem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.Malformed,
                $"License file could not be read: {ex.Message}");
        }
    }
}
