using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace OnlineTestSystem.Core.Services;

/// <summary>
/// 机器码生成：
/// · V1（兼容旧授权）：Windows 安装 GUID + 系统盘卷序列号；
/// · V2（推荐用于新授权）：在 V1 基础上加入 SMBIOS（主板/虚拟机）UUID，整盘克隆到另一台机器后
///   安装 GUID 与卷序列号会被一起复制，但主板 UUID 通常不同，V2 机器码随之变化。
/// 两者都用 SHA-256 摘要后格式化为 XXXX-XXXX-XXXX-XXXX-XXXX（80 bit）。
/// </summary>
public static class MachineCodeProvider
{
    private const int MachineCodeBytes = 10;
    private const uint SmbiosRawProvider = 0x52534D42; // 'RSMB'

    /// <summary>V1 机器码（兼容既有授权与旧发证流程）。</summary>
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

    /// <summary>V2 机器码：在 V1 的安装 GUID + 卷序列号之外加入 SMBIOS UUID；取不到有效 UUID 时退回 V1。</summary>
    public static string GetLocalMachineCodeV2()
    {
        try
        {
            string uuid = ReadSmbiosUuid();
            if (!string.IsNullOrWhiteSpace(uuid))
            {
                string guid = ReadMachineGuid();
                string volume = ReadSystemVolumeSerial();
                if (!string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(volume))
                    return ComputeMachineCodeV2(guid, volume, uuid);
            }
        }
        catch
        {
            // 老主板/受限系统/非 Windows：SMBIOS 读取失败不影响启动，退回 V1。
        }

        return GetLocalMachineCode();
    }

    /// <summary>本机可用于校验授权的候选机器码：优先 V2（新证绑定更强），并兼容 V1 旧证；自动去重。</summary>
    public static IReadOnlyList<string> GetLocalCandidateCodes()
    {
        string v2 = GetLocalMachineCodeV2();
        string v1 = GetLocalMachineCode();
        return MachineCodesEqual(v2, v1) ? new[] { v2 } : new[] { v2, v1 };
    }

    /// <summary>V1 纯计算入口（供测试与离线发证工具复用）。</summary>
    public static string ComputeMachineCode(string machineGuid, string volumeSerial)
    {
        string identity = $"{(machineGuid ?? string.Empty).Trim().ToUpperInvariant()}|" +
                          $"{(volumeSerial ?? string.Empty).Trim().ToUpperInvariant()}|OTS-MACHINE-V1";
        return FormatMachineCode(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    /// <summary>V2 纯计算入口：SMBIOS UUID 为空/无效时退回 V1。</summary>
    public static string ComputeMachineCodeV2(string machineGuid, string volumeSerial, string smbiosUuid)
    {
        string uuid = NormalizeSmbiosUuid(smbiosUuid);
        if (uuid.Length == 0) return ComputeMachineCode(machineGuid, volumeSerial);

        string identity = $"{(machineGuid ?? string.Empty).Trim().ToUpperInvariant()}|" +
                          $"{(volumeSerial ?? string.Empty).Trim().ToUpperInvariant()}|" +
                          $"{uuid}|OTS-MACHINE-V2";
        return FormatMachineCode(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string FormatMachineCode(byte[] hash)
    {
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

    /// <summary>
    /// 从原始 SMBIOS 表（GetSystemFirmwareTable('RSMB') 返回的 RawSMBIOSData）解析
    /// Type 1（System Information）里的 16 字节 UUID；找不到或全 0/全 FF 时返回空串。
    /// 公开出来供单元测试用合成数据验证解析逻辑。
    /// </summary>
    public static string ExtractSmbiosUuid(byte[]? raw)
    {
        if (raw == null || raw.Length < 8 + 0x18) return string.Empty;

        int tableLength = BitConverter.ToInt32(raw, 4);
        int end = Math.Min(raw.Length, 8 + Math.Max(0, tableLength));
        int offset = 8;
        while (offset + 4 <= end)
        {
            byte type = raw[offset];
            byte structLength = raw[offset + 1];
            if (structLength < 4) return string.Empty;
            if (type == 127) return string.Empty; // End-of-table
            if (type == 1)
            {
                if (structLength < 0x18) return string.Empty;
                var uuid = new byte[16];
                Array.Copy(raw, offset + 8, uuid, 0, 16);
                return IsUsableUuid(uuid) ? Convert.ToHexString(uuid) : string.Empty;
            }

            // 跳过格式化区 + 字符串集（以双 NUL 结尾；无字符串时紧跟两个 NUL）
            int next = offset + structLength;
            while (next + 1 < end && !(raw[next] == 0 && raw[next + 1] == 0)) next++;
            next += 2;
            if (next <= offset) return string.Empty;
            offset = next;
        }
        return string.Empty;
    }

    private static string NormalizeSmbiosUuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        }
        if (sb.Length == 0) return string.Empty;

        // 全 0 / 全 F 是未写入 UUID 的主板/虚拟机占位值，不能当作有效因子。
        string normalized = sb.ToString();
        bool allZero = true;
        bool allOnes = true;
        foreach (char c in normalized)
        {
            if (c != '0') allZero = false;
            if (c != 'F') allOnes = false;
        }
        return allZero || allOnes ? string.Empty : normalized;
    }

    private static bool IsUsableUuid(byte[] uuid)
    {
        bool allZero = true;
        bool allOnes = true;
        foreach (byte b in uuid)
        {
            if (b != 0x00) allZero = false;
            if (b != 0xFF) allOnes = false;
        }
        return !allZero && !allOnes;
    }

    private static string ReadSmbiosUuid()
    {
        if (!OperatingSystem.IsWindows()) return string.Empty;
        uint size = GetSystemFirmwareTable(SmbiosRawProvider, 0, null, 0);
        if (size < 8 + 0x18 || size > 1024 * 1024) return string.Empty;

        var buffer = new byte[size];
        uint written = GetSystemFirmwareTable(SmbiosRawProvider, 0, buffer, size);
        if (written == 0 || written > size) return string.Empty;
        return ExtractSmbiosUuid(buffer);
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(
        uint firmwareTableProviderSignature,
        uint firmwareTableId,
        byte[]? firmwareTableBuffer,
        uint bufferSize);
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

    /// <summary>系统日期早于上次运行日期（时钟回拨），有效期授权被拒绝。</summary>
    public const string ClockRollback = "ClockRollback";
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

    /// <summary>按单个机器码校验（发证工具/单测使用的精确入口）。</summary>
    public static MachineLicenseValidationResult Verify(
        string? licenseJson,
        string? currentMachineCode,
        string publicKeyPem,
        DateOnly? today = null)
        => VerifyCore(licenseJson, new[] { currentMachineCode ?? string.Empty }, publicKeyPem, today);

    /// <summary>按候选机器码列表校验：命中任意一个（如 V2 新码或 V1 旧码）即视为绑定本机。</summary>
    public static MachineLicenseValidationResult VerifyAny(
        string? licenseJson,
        IEnumerable<string>? currentMachineCodes,
        string publicKeyPem,
        DateOnly? today = null)
        => VerifyCore(
            licenseJson,
            (currentMachineCodes ?? Array.Empty<string>()).ToArray(),
            publicKeyPem,
            today);

    private static MachineLicenseValidationResult VerifyCore(
        string? licenseJson,
        IReadOnlyList<string> currentMachineCodes,
        string publicKeyPem,
        DateOnly? today)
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

        bool machineMatched = currentMachineCodes.Any(code => MachineCodeProvider.MachineCodesEqual(payload.MachineCode, code));
        if (!machineMatched)
        {
            string current = currentMachineCodes.FirstOrDefault() ?? string.Empty;
            return Invalid(MachineLicenseValidationResult.MachineMismatch,
                $"License is bound to {payload.MachineCode}, current machine is {current}.", payload);
        }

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
/// 有效期授权的时钟回拨防护：把最近一次成功校验时见到的最大日期写到数据目录的状态文件里，
/// 并附上带内置盐的 SHA-256 校验值防止随手篡改。
/// <para>
/// 规则：本机日期比状态里记录的日期早超过容差（<see cref="RollbackToleranceDays"/> 天）时视为回拨；
/// 对带有效期的授权直接拒绝（<see cref="MachineLicenseValidationResult.ClockRollback"/>），
/// 避免把系统时间调回去让过期授权继续可用；永久授权不受影响。
/// 状态文件不存在/损坏/校验不过时按首次运行处理（不阻断合法的新机器）。
/// </para>
/// <para>
/// 这是离线单机的威慑级防护：能同时改状态文件与了解算法的人仍可绕过，
/// 现场防篡改仍应依赖独立 Windows 账户、数据目录 ACL、BitLocker 等系统层手段。
/// </para>
/// </summary>
public static class LicenseClockGuard
{
    /// <summary>允许的日期回退容差（时区、校时、跨日边界等不应误伤）。</summary>
    public const int RollbackToleranceDays = 1;

    private const string ChecksumSalt = "OTS-LICENSE-CLOCK-V1";

    public sealed record ClockState(DateOnly LocalToday, DateOnly? LastSeen, bool RollbackDetected);

    /// <summary>读取状态并判断本机日期是否回拨；状态缺失/损坏按首次运行处理。</summary>
    public static ClockState Resolve(DateOnly localToday, string? statePath)
    {
        if (string.IsNullOrWhiteSpace(statePath)) return new ClockState(localToday, null, false);
        DateOnly? lastSeen = TryRead(statePath);
        if (lastSeen is not { } last) return new ClockState(localToday, null, false);

        bool rollback = localToday < last.AddDays(-RollbackToleranceDays);
        return new ClockState(localToday, last, rollback);
    }

    /// <summary>记录见过的最大日期；只在数值前进或首次创建时落盘，写失败静默忽略（不影响授权使用）。</summary>
    public static void Record(DateOnly localToday, string? statePath)
    {
        if (string.IsNullOrWhiteSpace(statePath)) return;
        DateOnly? lastSeen = TryRead(statePath);
        DateOnly target = lastSeen is { } last && last > localToday ? last : localToday;
        if (lastSeen == target && File.Exists(statePath)) return;
        TryWrite(statePath, target);
    }

    internal static DateOnly? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path, Encoding.UTF8);
            var file = JsonSerializer.Deserialize<ClockStateFile>(json);
            if (file == null || string.IsNullOrWhiteSpace(file.LastSeen)) return null;
            if (!DateOnly.TryParseExact(file.LastSeen, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateOnly lastSeen))
                return null;
            if (!string.Equals(file.Check, ComputeCheck(file.LastSeen), StringComparison.OrdinalIgnoreCase))
                return null;
            return lastSeen;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static void TryWrite(string path, DateOnly date)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            string lastSeen = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string json = JsonSerializer.Serialize(new ClockStateFile(lastSeen, ComputeCheck(lastSeen)));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
        {
            // 状态写不进去不能反过来阻止合法授权使用；下次启动再试。
        }
    }

    private static string ComputeCheck(string lastSeen)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{lastSeen}|{ChecksumSalt}")));

    private sealed record ClockStateFile(string LastSeen, string Check);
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
    public const string DefaultStateFileName = "license-state.json";

    /// <summary>
    /// 解析 license 查找顺序（去重、绝对路径）：
    /// · 配置为绝对路径：只认该路径（管理员显式指定，不再悄悄回退到别处）；
    /// · 配置为空/相对路径：程序目录下的配置值（默认 license.json）→ 程序目录 license.json → 数据根目录 license.json。
    ///   这样程序装在 Program Files 等只读目录时，可以把 license.json 放到数据根目录（默认 %ProgramData%\OnlineTestSystem）。
    /// </summary>
    public static IReadOnlyList<string> GetLicenseSearchPaths(string? configuredPath, string baseDirectory, string? dataRoot)
    {
        string baseDir = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory.Trim();
        var paths = new List<string>();
        void Add(string path)
        {
            string full = Path.GetFullPath(path);
            if (!paths.Contains(full, StringComparer.OrdinalIgnoreCase)) paths.Add(full);
        }

        string configured = (configuredPath ?? string.Empty).Trim();
        if (Path.IsPathRooted(configured))
        {
            Add(configured);
            return paths;
        }

        if (configured.Length > 0) Add(Path.Combine(baseDir, configured));
        Add(Path.Combine(baseDir, DefaultLicenseFileName));
        if (!string.IsNullOrWhiteSpace(dataRoot)) Add(Path.Combine(dataRoot.Trim(), DefaultLicenseFileName));
        return paths;
    }

    /// <summary>返回查找顺序中第一个存在的 license 文件；都不存在时返回第一候选（用于报错展示）。</summary>
    public static string ResolveLicensePath(string? configuredPath, string baseDirectory, string? dataRoot)
    {
        IReadOnlyList<string> candidates = GetLicenseSearchPaths(configuredPath, baseDirectory, dataRoot);
        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return candidates[0];
    }

    /// <summary>
    /// 校验授权文件。文件不存在返回 Missing。
    /// <paramref name="machineCode"/> 为 null 时按本机候选机器码（V2 优先，兼容 V1 旧证）匹配；
    /// <paramref name="statePath"/> 非空时启用有效期授权的时钟回拨防护（推荐传数据根目录下的 license-state.json）。
    /// </summary>
    public static MachineLicenseValidationResult VerifyFile(
        string licensePath,
        string? machineCode = null,
        DateOnly? today = null,
        string? statePath = null,
        string? publicKeyPem = null)
    {
        string displayCode = machineCode ?? MachineCodeProvider.GetLocalMachineCode();
        if (string.IsNullOrWhiteSpace(licensePath) || !File.Exists(licensePath))
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.Missing,
                "License file is missing.",
                new MachineLicensePayload { MachineCode = displayCode });

        DateOnly localToday = today ?? DateOnly.FromDateTime(DateTime.Now);
        LicenseClockGuard.ClockState clock = LicenseClockGuard.Resolve(localToday, statePath);

        string json;
        try
        {
            json = File.ReadAllText(licensePath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.Malformed,
                $"License file could not be read: {ex.Message}");
        }

        string[] codes = machineCode != null
            ? new[] { machineCode }
            : MachineCodeProvider.GetLocalCandidateCodes().ToArray();

        MachineLicenseValidationResult result = MachineLicenseCodec.VerifyAny(
            json, codes, publicKeyPem ?? PublicKeyPem, localToday);
        if (!result.IsValid) return result;

        // 有效期授权 + 时钟回拨：直接拒绝，不能用“把时间调回去”的方式续命。
        if (clock.RollbackDetected && result.Payload?.ExpiresAt is not null)
        {
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.ClockRollback,
                $"System date {localToday:yyyy-MM-dd} is earlier than the last recorded date {clock.LastSeen:yyyy-MM-dd}; expiring license rejected. Correct the system clock and retry.",
                result.Payload);
        }

        LicenseClockGuard.Record(localToday, statePath);
        return result;
    }
}
