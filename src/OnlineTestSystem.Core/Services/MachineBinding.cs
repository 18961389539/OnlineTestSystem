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
/// <summary>SMBIOS 中与机器绑定相关的只读信息（Type 0 BIOS / Type 1 System）。</summary>
public sealed record SmbiosSystemInfo(
    string Uuid,
    string BiosVendor,
    string BiosVersion,
    string SystemManufacturer,
    string SystemProduct,
    string SystemSerial);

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

    /// <summary>
    /// V3 机器码（推荐用于新授权）：在 V2 的 GUID + 卷序列号 + SMBIOS UUID 之外，
    /// 再加入 CPU 标识（注册表 ProcessorNameString + Identifier）与 SMBIOS 中读到的
    /// BIOS 厂商/版本、整机厂商/型号/序列号，整盘克隆或换 CPU/主板后机器码都会变化。
    /// 任一关键因子（SMBIOS UUID / CPU 标识）读不到时退回 V2，保证不会比 V2 更弱或启动失败。
    /// </summary>
    public static string GetLocalMachineCodeV3()
    {
        try
        {
            string guid = ReadMachineGuid();
            string volume = ReadSystemVolumeSerial();
            if (string.IsNullOrWhiteSpace(guid) || string.IsNullOrWhiteSpace(volume))
                return GetLocalMachineCodeV2();

            SmbiosSystemInfo? info = ReadSmbiosInfo();
            string uuid = info?.Uuid ?? string.Empty;
            string cpu = ReadCpuIdentifier();
            if (uuid.Length == 0 || cpu.Length == 0)
                return GetLocalMachineCodeV2();

            return ComputeMachineCodeV3(
                guid, volume, uuid, cpu,
                info!.BiosVendor, info.BiosVersion,
                info.SystemManufacturer, info.SystemProduct, info.SystemSerial);
        }
        catch
        {
            // 注册表/SMBIOS/磁盘读取失败：退回 V2，不影响启动。
            return GetLocalMachineCodeV2();
        }
    }

    /// <summary>本机可用于校验授权的候选机器码：优先 V3，兼容 V2 与 V1 旧证；自动去重。</summary>
    public static IReadOnlyList<string> GetLocalCandidateCodes()
    {
        var codes = new List<string>(3);
        void Add(string code)
        {
            if (!string.IsNullOrWhiteSpace(code) && !codes.Any(existing => MachineCodesEqual(existing, code)))
                codes.Add(code);
        }

        Add(GetLocalMachineCodeV3());
        Add(GetLocalMachineCodeV2());
        Add(GetLocalMachineCode());
        return codes;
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

    /// <summary>V3 纯计算入口：SMBIOS UUID 为空/无效时退回 V2；其余因子做去空白/大写归一化。</summary>
    public static string ComputeMachineCodeV3(
        string machineGuid,
        string volumeSerial,
        string smbiosUuid,
        string cpuId,
        string biosVendor,
        string biosVersion,
        string systemManufacturer,
        string systemProduct,
        string systemSerial)
    {
        string uuid = NormalizeSmbiosUuid(smbiosUuid);
        if (uuid.Length == 0) return ComputeMachineCodeV2(machineGuid, volumeSerial, smbiosUuid);

        string identity =
            $"{(machineGuid ?? string.Empty).Trim().ToUpperInvariant()}|" +
            $"{(volumeSerial ?? string.Empty).Trim().ToUpperInvariant()}|" +
            $"{uuid}|" +
            $"{NormalizeFactorText(cpuId)}|" +
            $"{NormalizeFactorText(biosVendor)}|" +
            $"{NormalizeFactorText(biosVersion)}|" +
            $"{NormalizeFactorText(systemManufacturer)}|" +
            $"{NormalizeFactorText(systemProduct)}|" +
            $"{NormalizeFactorText(systemSerial)}|OTS-MACHINE-V3";
        return FormatMachineCode(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string NormalizeFactorText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts).ToUpperInvariant();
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
        => ExtractSmbiosInfo(raw)?.Uuid ?? string.Empty;

    /// <summary>
    /// 解析原始 SMBIOS 表（RawSMBIOSData）中的 Type 0（BIOS 信息）与 Type 1（整机信息）：
    /// UUID、BIOS 厂商/版本、整机厂商/型号/序列号。解析不到任何目标结构时返回 null。
    /// 公开出来供单元测试用合成数据验证。
    /// </summary>
    public static SmbiosSystemInfo? ExtractSmbiosInfo(byte[]? raw)
    {
        if (raw == null || raw.Length < 8) return null;

        int tableLength = BitConverter.ToInt32(raw, 4);
        int end = Math.Min(raw.Length, 8 + Math.Max(0, tableLength));
        int offset = 8;
        string uuid = string.Empty;
        string biosVendor = string.Empty;
        string biosVersion = string.Empty;
        string systemManufacturer = string.Empty;
        string systemProduct = string.Empty;
        string systemSerial = string.Empty;
        bool found = false;

        while (offset + 4 <= end)
        {
            byte type = raw[offset];
            byte structLength = raw[offset + 1];
            if (structLength < 4) break; // 畸形结构
            if (type == 127) break; // End-of-table
            int formattedEnd = offset + structLength;
            if (formattedEnd > end) break;

            // 字符串集：紧跟在格式化区之后，每条以 NUL 分隔，集合以双 NUL 结尾
            // （无字符串时紧跟两个 NUL）。先定位双 NUL 再拆分，避免把集合结尾误当成普通 NUL 跳过。
            int stringsStart = formattedEnd;
            int stringsTerminator = stringsStart;
            while (stringsTerminator + 1 < end
                   && !(raw[stringsTerminator] == 0 && raw[stringsTerminator + 1] == 0))
            {
                stringsTerminator++;
            }

            var strings = new List<string>(4);
            int pos;
            if (stringsTerminator + 1 < end)
            {
                int cursor = stringsStart;
                while (cursor < stringsTerminator)
                {
                    int strEnd = cursor;
                    while (strEnd < stringsTerminator && raw[strEnd] != 0) strEnd++;
                    strings.Add(Encoding.ASCII.GetString(raw, cursor, strEnd - cursor));
                    cursor = strEnd + 1;
                }
                pos = stringsTerminator + 2;
            }
            else
            {
                pos = end;
            }

            string GetString(int index)
                => index >= 1 && index <= strings.Count ? strings[index - 1] : string.Empty;

            if (type == 0)
            {
                if (structLength > 4) biosVendor = GetString(raw[offset + 4]);
                if (structLength > 5) biosVersion = GetString(raw[offset + 5]);
                found = true;
            }
            else if (type == 1)
            {
                if (structLength >= 0x18)
                {
                    var uuidBytes = new byte[16];
                    Array.Copy(raw, offset + 8, uuidBytes, 0, 16);
                    if (IsUsableUuid(uuidBytes)) uuid = Convert.ToHexString(uuidBytes);
                }
                if (structLength > 4) systemManufacturer = GetString(raw[offset + 4]);
                if (structLength > 5) systemProduct = GetString(raw[offset + 5]);
                if (structLength > 7) systemSerial = GetString(raw[offset + 7]);
                found = true;
            }

            if (pos <= offset) break; // 防御畸形结构死循环
            offset = pos;
        }

        return found
            ? new SmbiosSystemInfo(uuid, biosVendor, biosVersion, systemManufacturer, systemProduct, systemSerial)
            : null;
    }

    private static string ReadSmbiosUuid() => ReadSmbiosInfo()?.Uuid ?? string.Empty;

    private static SmbiosSystemInfo? ReadSmbiosInfo()
    {
        byte[]? raw = ReadSmbiosRaw();
        return raw == null ? null : ExtractSmbiosInfo(raw);
    }

    private static byte[]? ReadSmbiosRaw()
    {
        if (!OperatingSystem.IsWindows()) return null;
        uint size = GetSystemFirmwareTable(SmbiosRawProvider, 0, null, 0);
        if (size < 8 + 0x18 || size > 1024 * 1024) return null;

        var buffer = new byte[size];
        uint written = GetSystemFirmwareTable(SmbiosRawProvider, 0, buffer, size);
        if (written == 0 || written > size) return null;
        return buffer;
    }

    /// <summary>CPU 标识（注册表 ProcessorNameString + Identifier）；读不到时返回空串（V3 退回 V2）。</summary>
    private static string ReadCpuIdentifier()
    {
        if (!OperatingSystem.IsWindows()) return string.Empty;
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            if (key == null) return string.Empty;
            string name = key.GetValue("ProcessorNameString") as string ?? string.Empty;
            string identifier = key.GetValue("Identifier") as string ?? string.Empty;
            string combined = NormalizeFactorText($"{name} {identifier}");
            return combined;
        }
        catch
        {
            return string.Empty;
        }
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

    /// <summary>授权时钟状态副本存在但被篡改/损坏，有效期授权被拒绝。</summary>
    public const string StateTampered = "StateTampered";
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
/// 有效期授权的时钟回拨防护（加固版）：
/// <para>
/// · 状态同时写入多处冗余位置：数据根目录 license-state.json、数据根目录 State\license-clock.json、
///   %LOCALAPPDATA%\OnlineTestSystem\license-clock.json 以及当前用户注册表；
/// · 状态内容使用绑定本机机器码的 HMAC-SHA256 防篡改（兼容读取旧版静态盐 Check 文件并自动升级）；
/// · 任一副本存在但校验不过 = 篡改（TamperDetected），有效期授权直接拒绝（StateTampered）；
/// · 取所有有效副本中的最大日期判断回拨，删除单份副本无法回退已记录的日期；
/// · 对永久授权不阻断，保持与旧版一致。
/// </para>
/// <para>
/// 这是离线单机的威慑级防护：拥有本机管理员权限并同时清除所有副本的人仍可绕过，
/// 现场防篡改仍应依赖独立 Windows 账户、数据目录 ACL、BitLocker 等系统层手段。
/// </para>
/// </summary>
public static class LicenseClockGuard
{
    /// <summary>允许的日期回退容差（时区、校时、跨日边界等不应误伤）。</summary>
    public const int RollbackToleranceDays = 1;

    private const string ChecksumSalt = "OTS-LICENSE-CLOCK-V1";
    private const string HmacSalt = "OTS-LICENSE-CLOCK-HMAC-V2";
    private const string RegistrySubKey = @"Software\OnlineTestSystem\License";
    private const string RegistryValueName = "ClockState";

    private static readonly Lazy<byte[]> StateKey = new(() =>
    {
        string machine = MachineCodeProvider.GetLocalMachineCodeV3();
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{machine}|{HmacSalt}"));
    });

    public sealed record ClockState(
        DateOnly LocalToday,
        DateOnly? LastSeen,
        bool RollbackDetected,
        bool TamperDetected = false);

    /// <summary>兼容旧调用：按单个状态文件校验（启用篡改检测，不访问注册表）。</summary>
    public static ClockState Resolve(DateOnly localToday, string? statePath)
        => Resolve(localToday,
            string.IsNullOrWhiteSpace(statePath) ? Array.Empty<string>() : new[] { statePath },
            includeRegistry: false);

    /// <summary>多副本读取并判断回拨/篡改；任一副本损坏或 HMAC 不符都会置位 TamperDetected。</summary>
    public static ClockState Resolve(DateOnly localToday, IReadOnlyList<string>? statePaths, bool includeRegistry)
    {
        DateOnly? maxLastSeen = null;
        bool tampered = false;

        foreach (string path in DistinctPaths(statePaths))
        {
            if (!File.Exists(path)) continue;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (TryParseState(json, out DateOnly lastSeen, out bool invalid))
                {
                    if (maxLastSeen is null || lastSeen > maxLastSeen.Value) maxLastSeen = lastSeen;
                }
                else if (invalid)
                {
                    tampered = true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or NotSupportedException or ArgumentException)
            {
                tampered = true;
            }
        }

        if (includeRegistry)
        {
            string? json = TryReadRegistry();
            if (json != null)
            {
                if (TryParseState(json, out DateOnly lastSeen, out bool invalid))
                {
                    if (maxLastSeen is null || lastSeen > maxLastSeen.Value) maxLastSeen = lastSeen;
                }
                else if (invalid)
                {
                    tampered = true;
                }
            }
        }

        bool rollback = maxLastSeen is { } last
                        && localToday < last.AddDays(-RollbackToleranceDays);
        return new ClockState(localToday, maxLastSeen, rollback, tampered);
    }

    /// <summary>兼容旧调用：写入单个状态文件（新格式，带 HMAC）。</summary>
    public static void Record(DateOnly localToday, string? statePath)
        => Record(localToday,
            string.IsNullOrWhiteSpace(statePath) ? Array.Empty<string>() : new[] { statePath },
            includeRegistry: false);

    /// <summary>
    /// 记录见过的最大日期到全部状态位置（仅前进不后退）；写失败静默忽略，不影响合法授权使用。
    /// 新格式同时写旧版 Check 字段（便于回退旧版本程序）与绑定本机的 HMAC。
    /// </summary>
    public static void Record(DateOnly localToday, IReadOnlyList<string>? statePaths, bool includeRegistry)
    {
        string[] paths = DistinctPaths(statePaths);
        if (paths.Length == 0 && !includeRegistry) return;

        ClockState current = Resolve(localToday, paths, includeRegistry);
        DateOnly target = current.LastSeen is { } last && last > localToday ? last : localToday;
        string lastSeen = target.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string legacyCheck = ComputeCheck(lastSeen);
        string hmac = ComputeHmac(lastSeen);

        string json = JsonSerializer.Serialize(new ClockStateFile
        {
            Version = 2,
            LastSeen = lastSeen,
            Check = legacyCheck,
            Hmac = hmac
        });

        foreach (string path in paths)
        {
            TryWrite(path, json);
        }

        if (includeRegistry)
        {
            TryWriteRegistry(json);
        }
    }

    internal static DateOnly? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string json = File.ReadAllText(path, Encoding.UTF8);
            return TryParseState(json, out DateOnly lastSeen, out _) ? lastSeen : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static string[] DistinctPaths(IReadOnlyList<string>? statePaths)
    {
        if (statePaths == null || statePaths.Count == 0) return Array.Empty<string>();
        var result = new List<string>(statePaths.Count);
        foreach (string path in statePaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string full = Path.GetFullPath(path);
            if (!result.Contains(full, StringComparer.OrdinalIgnoreCase)) result.Add(full);
        }
        return result.ToArray();
    }

    private static bool TryParseState(string json, out DateOnly lastSeen, out bool invalid)
    {
        lastSeen = default;
        invalid = false;
        try
        {
            ClockStateFile? file = JsonSerializer.Deserialize<ClockStateFile>(json);
            if (file == null || string.IsNullOrWhiteSpace(file.LastSeen)
                || !DateOnly.TryParseExact(file.LastSeen, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateOnly parsed))
            {
                invalid = true;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(file.Hmac))
            {
                if (!FixedTimeEqualsHex(ComputeHmac(file.LastSeen), file.Hmac))
                {
                    invalid = true;
                    return false;
                }
                lastSeen = parsed;
                return true;
            }

            // 兼容旧版只有静态盐 Check 的状态文件：校验通过后下次 Record 会自动升级为 HMAC 格式。
            if (!string.IsNullOrWhiteSpace(file.Check))
            {
                if (!string.Equals(file.Check, ComputeCheck(file.LastSeen), StringComparison.OrdinalIgnoreCase))
                {
                    invalid = true;
                    return false;
                }
                lastSeen = parsed;
                return true;
            }

            invalid = true;
            return false;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            invalid = true;
            return false;
        }
    }

    private static bool FixedTimeEqualsHex(string expectedHex, string actual)
    {
        string normalized = actual.Trim();
        if (normalized.Length != expectedHex.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHex),
            Encoding.ASCII.GetBytes(normalized.ToUpperInvariant()));
    }

    private static void TryWrite(string path, string json)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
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

    private static string? TryReadRegistry()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistrySubKey, writable: false);
            return key?.GetValue(RegistryValueName) as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static void TryWriteRegistry(string json)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RegistrySubKey);
            key?.SetValue(RegistryValueName, json, RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 注册表不可写时忽略，文件副本仍生效。
        }
    }

    private static string ComputeCheck(string lastSeen)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{lastSeen}|{ChecksumSalt}")));

    private static string ComputeHmac(string lastSeen)
        => Convert.ToHexString(HMACSHA256.HashData(StateKey.Value, Encoding.UTF8.GetBytes(lastSeen)));

    /// <summary>状态文件 DTO（保持属性名与旧版 JSON 兼容；Obfuscar 已跳过重命名）。</summary>
    private sealed class ClockStateFile
    {
        public int Version { get; set; } = 1;
        public string LastSeen { get; set; } = string.Empty;
        public string? Check { get; set; }
        public string? Hmac { get; set; }
    }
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
    /// 授权时钟状态的冗余副本位置（按优先级）：数据根 license-state.json、
    /// 数据根 State\license-clock.json、当前用户 LocalAppData\OnlineTestSystem\license-clock.json。
    /// 注册表副本由 <see cref="LicenseClockGuard"/> 在启用 includeRegistry 时额外读写。
    /// </summary>
    public static IReadOnlyList<string> GetLicenseStatePaths(string? dataRoot)
    {
        var paths = new List<string>(3);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Path.GetFullPath(path);
            if (!paths.Contains(full, StringComparer.OrdinalIgnoreCase)) paths.Add(full);
        }

        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            string root = dataRoot.Trim();
            Add(Path.Combine(root, DefaultStateFileName));
            Add(Path.Combine(root, "State", "license-clock.json"));
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            Add(Path.Combine(localAppData, "OnlineTestSystem", "license-clock.json"));
        }

        return paths;
    }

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
    /// <paramref name="machineCode"/> 为 null 时按本机候选机器码（V3 优先，兼容 V2/V1 旧证）匹配；
    /// <paramref name="statePath"/> / <paramref name="additionalStatePaths"/> 非空时启用有效期授权的
    /// 时钟回拨与多副本篡改防护；<paramref name="useRegistryState"/> 为 true 时额外读写当前用户注册表副本。
    /// </summary>
    public static MachineLicenseValidationResult VerifyFile(
        string licensePath,
        string? machineCode = null,
        DateOnly? today = null,
        string? statePath = null,
        string? publicKeyPem = null,
        IReadOnlyList<string>? additionalStatePaths = null,
        bool useRegistryState = false)
    {
        string displayCode = machineCode ?? MachineCodeProvider.GetLocalMachineCodeV3();
        if (string.IsNullOrWhiteSpace(licensePath) || !File.Exists(licensePath))
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.Missing,
                "License file is missing.",
                new MachineLicensePayload { MachineCode = displayCode });

        DateOnly localToday = today ?? DateOnly.FromDateTime(DateTime.Now);
        var statePaths = new List<string>();
        if (!string.IsNullOrWhiteSpace(statePath)) statePaths.Add(statePath);
        if (additionalStatePaths != null) statePaths.AddRange(additionalStatePaths);
        LicenseClockGuard.ClockState clock = LicenseClockGuard.Resolve(
            localToday, statePaths, useRegistryState);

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

        bool expiring = result.Payload?.ExpiresAt is not null;

        // 有效期授权 + 状态副本被篡改/损坏：直接拒绝（fail-closed）。
        if (expiring && clock.TamperDetected)
        {
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.StateTampered,
                "License clock state is corrupted or tampered with; expiring license rejected.",
                result.Payload);
        }

        // 有效期授权 + 时钟回拨：直接拒绝，不能用“把时间调回去”的方式续命。
        if (expiring && clock.RollbackDetected)
        {
            return new MachineLicenseValidationResult(
                false,
                MachineLicenseValidationResult.ClockRollback,
                $"System date {localToday:yyyy-MM-dd} is earlier than the last recorded date {clock.LastSeen:yyyy-MM-dd}; expiring license rejected. Correct the system clock and retry.",
                result.Payload);
        }

        LicenseClockGuard.Record(localToday, statePaths, useRegistryState);
        return result;
    }
}
