using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

/// <summary>
/// 机器绑定：机器码计算稳定可读、签名授权文件校验（有效/篡改/换机/过期/格式错误）。
/// </summary>
public class MachineBindingTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);

    [Fact]
    public void MachineCode_IsDeterministicFormattedAndCaseInsensitive()
    {
        string a = MachineCodeProvider.ComputeMachineCode("guid-123", "1A2B3C4D");
        string b = MachineCodeProvider.ComputeMachineCode("  GUID-123 ", "1a2b3c4d");
        string c = MachineCodeProvider.ComputeMachineCode("guid-124", "1A2B3C4D");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Matches("^[0-9A-F]{4}(-[0-9A-F]{4}){4}$", a);
        Assert.True(MachineCodeProvider.MachineCodesEqual(a, a.Replace("-", "").ToLowerInvariant()));
        Assert.False(MachineCodeProvider.MachineCodesEqual(a, c));
        Assert.Equal(a, MachineCodeProvider.CanonicalizeMachineCode(a.Replace("-", "").ToLowerInvariant()));
    }

    [Fact]
    public void LocalMachineCode_IsReadableAndStable()
    {
        string first = MachineCodeProvider.GetLocalMachineCode();
        string second = MachineCodeProvider.GetLocalMachineCode();
        Assert.Matches("^[0-9A-F]{4}(-[0-9A-F]{4}){4}$", first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void EmbeddedPublicKey_IsValidEcKey()
    {
        using ECDsa key = ECDsa.Create();
        key.ImportFromPem(MachineBindingVerifier.PublicKeyPem);
        Assert.Equal(256, key.KeySize);
    }

    [Fact]
    public void SignedLicense_MatchingMachine_IsAccepted()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        const string machine = "1111-2222-3333-4444-5555";
        string json = MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
        {
            MachineCode = machine,
            Holder = "TEST-PC",
            LicenseId = "LIC-TEST",
            IssuedAt = Today,
            ExpiresAt = null
        }, key);

        MachineLicenseValidationResult result = MachineLicenseCodec.Verify(json, machine, publicPem, Today);

        Assert.True(result.IsValid, result.Message);
        Assert.Equal(MachineLicenseValidationResult.Ok, result.ReasonCode);
        Assert.Equal("TEST-PC", result.Payload!.Holder);
        Assert.Equal("LIC-TEST", result.Payload.LicenseId);
    }

    [Fact]
    public void SignedLicense_TamperedPayload_IsRejected()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        const string machine = "1111-2222-3333-4444-5555";
        string json = MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
        {
            MachineCode = machine,
            IssuedAt = Today
        }, key);

        using JsonDocument doc = JsonDocument.Parse(json);
        string payload = doc.RootElement.GetProperty("payload").GetString()!;
        string signature = doc.RootElement.GetProperty("signature").GetString()!;
        byte[] bytes = Convert.FromBase64String(payload);
        bytes[5] ^= 0x7F;
        string tampered = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["payload"] = Convert.ToBase64String(bytes),
            ["signature"] = signature
        });

        MachineLicenseValidationResult result = MachineLicenseCodec.Verify(tampered, machine, publicPem, Today);

        Assert.False(result.IsValid);
        Assert.Equal(MachineLicenseValidationResult.InvalidSignature, result.ReasonCode);
    }

    [Fact]
    public void SignedLicense_OtherMachineOrExpired_IsRejected()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        string json = MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
        {
            MachineCode = "AAAA-BBBB-CCCC-DDDD-EEEE",
            IssuedAt = new DateOnly(2026, 1, 1),
            ExpiresAt = new DateOnly(2026, 12, 30)
        }, key);

        MachineLicenseValidationResult mismatch = MachineLicenseCodec.Verify(
            json, "1111-2222-3333-4444-5555", publicPem, Today);
        Assert.False(mismatch.IsValid);
        Assert.Equal(MachineLicenseValidationResult.MachineMismatch, mismatch.ReasonCode);

        MachineLicenseValidationResult expired = MachineLicenseCodec.Verify(
            json, "AAAA-BBBB-CCCC-DDDD-EEEE", publicPem, Today);
        Assert.False(expired.IsValid);
        Assert.Equal(MachineLicenseValidationResult.Expired, expired.ReasonCode);

        // 到期当天仍有效（按日期闭区间）。
        MachineLicenseValidationResult lastDay = MachineLicenseCodec.Verify(
            json, "AAAA-BBBB-CCCC-DDDD-EEEE", publicPem, new DateOnly(2026, 12, 30));
        Assert.True(lastDay.IsValid, lastDay.Message);
    }

    [Fact]
    public void InvalidLicenseText_ReturnsExplicitReason()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();

        Assert.Equal(MachineLicenseValidationResult.Missing,
            MachineLicenseCodec.Verify(null, "AAAA", publicPem, Today).ReasonCode);
        Assert.Equal(MachineLicenseValidationResult.Missing,
            MachineLicenseCodec.Verify("  ", "AAAA", publicPem, Today).ReasonCode);
        Assert.Equal(MachineLicenseValidationResult.Malformed,
            MachineLicenseCodec.Verify("{not json", "AAAA", publicPem, Today).ReasonCode);
        Assert.Equal(MachineLicenseValidationResult.Malformed,
            MachineLicenseCodec.Verify("{\"payload\":\"abc\",\"signature\":\"!!!\"}", "AAAA", publicPem, Today).ReasonCode);
    }

    [Fact]
    public void VerifyFile_MissingFile_ReturnsMissingWithCurrentMachineCode()
    {
        string missing = Path.Combine(Path.GetTempPath(), $"ots-missing-{Guid.NewGuid():N}.json");
        string machine = MachineCodeProvider.GetLocalMachineCode();

        MachineLicenseValidationResult result = MachineBindingVerifier.VerifyFile(missing, machine);

        Assert.False(result.IsValid);
        Assert.Equal(MachineLicenseValidationResult.Missing, result.ReasonCode);
        Assert.Equal(machine, result.Payload!.MachineCode);
    }

    // ── V2 机器码（加入 SMBIOS UUID）────────────────────────────────────────

    [Fact]
    public void MachineCodeV2_ChangesWithSmbiosUuid_AndFallsBackToV1WhenUnavailable()
    {
        string v1 = MachineCodeProvider.ComputeMachineCode("guid-123", "1A2B3C4D");
        string a = MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "00112233445566778899AABBCCDDEEFF");
        string same = MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "00112233-4455-6677-8899-aabbccddeeff");
        string b = MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "FFEEDDCCBBAA99887766554433221100");

        // 同一块主板的机器码稳定（分隔符/大小写不影响）；换主板（UUID 变化）即使 GUID/卷序列号被克隆也会变。
        Assert.Equal(a, same);
        Assert.NotEqual(a, b);
        Assert.NotEqual(v1, a);
        Assert.Matches("^[0-9A-F]{4}(-[0-9A-F]{4}){4}$", a);

        // 取不到 SMBIOS UUID 时退回 V1。
        Assert.Equal(v1, MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "  "));
        Assert.Equal(v1, MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "00000000000000000000000000000000"));
        Assert.Equal(v1, MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF"));
    }

    [Fact]
    public void ExtractSmbiosUuid_ParsesType1Uuid_AndSkipsOtherStructures()
    {
        byte[] uuid = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");

        Assert.Equal(Convert.ToHexString(uuid), MachineCodeProvider.ExtractSmbiosUuid(BuildRawSmbios(uuid)));

        // 全 0 / 全 FF 的 UUID 视为不可用（部分虚拟机/主板不写 UUID）。
        Assert.Equal(string.Empty, MachineCodeProvider.ExtractSmbiosUuid(BuildRawSmbios(new byte[16])));
        Assert.Equal(string.Empty,
            MachineCodeProvider.ExtractSmbiosUuid(BuildRawSmbios(Enumerable.Repeat((byte)0xFF, 16).ToArray())));

        // 截断/空数据不抛异常。
        Assert.Equal(string.Empty, MachineCodeProvider.ExtractSmbiosUuid(null));
        Assert.Equal(string.Empty, MachineCodeProvider.ExtractSmbiosUuid(Array.Empty<byte>()));
        Assert.Equal(string.Empty, MachineCodeProvider.ExtractSmbiosUuid(new byte[12]));
    }

    /// <summary>拼一段最小 RawSMBIOSData：Type 0（带字符串集）→ Type 1（含 UUID）→ End-of-table。</summary>
    private static byte[] BuildRawSmbios(byte[] uuid)
    {
        var table = new List<byte>();
        // Type 0 BIOS Information：type=0, len=4, handle=0x0000, 紧跟空字符串集（双 NUL）。
        table.AddRange(new byte[] { 0, 4, 0, 0, 0, 0 });
        // Type 1 System Information：type=1, len=0x18, handle=0x0001,
        // 4 个字符串索引（Manufacturer/Product/Version/Serial）+ 16 字节 UUID。
        table.AddRange(new byte[] { 1, 0x18, 1, 0, 1, 2, 3, 4 });
        table.AddRange(uuid);
        table.AddRange(new byte[] { 0, 0 });      // 空字符串集
        table.AddRange(new byte[] { 127, 4, 0, 0, 0, 0 }); // End-of-table

        var raw = new List<byte> { 2, 3, 2, 0 };
        raw.AddRange(BitConverter.GetBytes(table.Count));
        raw.AddRange(table);
        return raw.ToArray();
    }

    // ── 授权文件查找顺序 ───────────────────────────────────────────────────

    [Fact]
    public void LicenseSearchPaths_RelativeOrEmpty_FallsBackToProgramDirThenDataRoot()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "ots-base");
        string dataRoot = Path.Combine(Path.GetTempPath(), "ots-data");

        var configured = MachineBindingVerifier.GetLicenseSearchPaths("license.json", baseDir, dataRoot);
        Assert.Equal(new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "license.json")),
            Path.GetFullPath(Path.Combine(dataRoot, "license.json"))
        }, configured);

        var empty = MachineBindingVerifier.GetLicenseSearchPaths("  ", baseDir, dataRoot);
        Assert.Equal(configured, empty);

        var customRelative = MachineBindingVerifier.GetLicenseSearchPaths("lic/my.json", baseDir, dataRoot);
        Assert.Equal(3, customRelative.Count);
        Assert.Equal(Path.GetFullPath(Path.Combine(baseDir, "lic", "my.json")), customRelative[0]);
        Assert.Equal(Path.GetFullPath(Path.Combine(dataRoot, "license.json")), customRelative[2]);
    }

    [Fact]
    public void LicenseSearchPaths_AbsolutePath_IsAuthoritativeWithoutFallback()
    {
        string absolute = Path.Combine(Path.GetTempPath(), "ots-lic-dir", "license.json");
        var paths = MachineBindingVerifier.GetLicenseSearchPaths(absolute, Path.Combine(Path.GetTempPath(), "ots-base"),
            Path.Combine(Path.GetTempPath(), "ots-data"));

        var only = Assert.Single(paths);
        Assert.Equal(Path.GetFullPath(absolute), only);
    }

    [Fact]
    public void ResolveLicensePath_FallsBackToDataRoot_WhenProgramDirHasNoLicense()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ots-lic-{Guid.NewGuid():N}");
        string programDir = Path.Combine(dir, "app");
        string dataRoot = Path.Combine(dir, "data");
        Directory.CreateDirectory(programDir);
        Directory.CreateDirectory(dataRoot);
        try
        {
            string inData = Path.Combine(dataRoot, "license.json");
            File.WriteAllText(inData, "{}");

            // 程序目录（只读安装目录）没有时用数据根目录的 license。
            Assert.Equal(inData, MachineBindingVerifier.ResolveLicensePath("license.json", programDir, dataRoot));

            // 显式绝对路径不存在时不回退，避免"以为在用指定授权，实际用了别的"。
            string absoluteMissing = Path.Combine(dir, "missing", "license.json");
            Assert.Equal(absoluteMissing,
                MachineBindingVerifier.ResolveLicensePath(absoluteMissing, programDir, dataRoot));

            // 程序目录有则优先于数据目录。
            string inProgram = Path.Combine(programDir, "license.json");
            File.WriteAllText(inProgram, "{}");
            Assert.Equal(inProgram, MachineBindingVerifier.ResolveLicensePath("license.json", programDir, dataRoot));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ── 有效期授权的时钟回拨防护 ───────────────────────────────────────────

    [Fact]
    public void ClockGuard_RecordsMaxDate_AndDetectsRollbackBeyondTolerance()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ots-clock-{Guid.NewGuid():N}");
        string state = Path.Combine(dir, "license-state.json");
        try
        {
            Assert.Null(LicenseClockGuard.Resolve(new DateOnly(2026, 12, 31), state).LastSeen);
            Assert.False(LicenseClockGuard.Resolve(new DateOnly(2026, 12, 31), state).RollbackDetected);

            LicenseClockGuard.Record(new DateOnly(2026, 12, 31), state);
            var sameDay = LicenseClockGuard.Resolve(new DateOnly(2026, 12, 31), state);
            Assert.Equal(new DateOnly(2026, 12, 31), sameDay.LastSeen);
            Assert.False(sameDay.RollbackDetected);

            // 1 天容差内（时区/校时/跨日）不判回拨；回拨 2 天以上才拒绝。
            Assert.False(LicenseClockGuard.Resolve(new DateOnly(2026, 12, 30), state).RollbackDetected);
            Assert.True(LicenseClockGuard.Resolve(new DateOnly(2026, 12, 29), state).RollbackDetected);

            // 记录只前进不后退。
            LicenseClockGuard.Record(new DateOnly(2027, 1, 5), state);
            LicenseClockGuard.Record(new DateOnly(2026, 12, 20), state);
            Assert.Equal(new DateOnly(2027, 1, 5), LicenseClockGuard.Resolve(new DateOnly(2027, 1, 5), state).LastSeen);

            // 状态文件被手改 → 校验不过 → 按首次运行处理，不误判正常机器。
            File.WriteAllText(state, File.ReadAllText(state).Replace("2027-01-05", "2028-01-05"));
            var tampered = LicenseClockGuard.Resolve(new DateOnly(2026, 12, 1), state);
            Assert.Null(tampered.LastSeen);
            Assert.False(tampered.RollbackDetected);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VerifyFile_ExpiringLicense_RejectsClockRollback_ButPermanentLicenseIgnoresIt()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        const string machine = "1111-2222-3333-4444-5555";
        string dir = Path.Combine(Path.GetTempPath(), $"ots-rollback-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string expiringPath = Path.Combine(dir, "expiring.json");
            File.WriteAllText(expiringPath, MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
            {
                MachineCode = machine,
                IssuedAt = new DateOnly(2026, 1, 1),
                ExpiresAt = new DateOnly(2026, 12, 31)
            }, key));
            string permanentPath = Path.Combine(dir, "permanent.json");
            File.WriteAllText(permanentPath, MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
            {
                MachineCode = machine,
                IssuedAt = new DateOnly(2026, 1, 1)
            }, key));
            string state = Path.Combine(dir, "license-state.json");

            // 到期日当天校验通过并写入上次运行日期。
            var valid = MachineBindingVerifier.VerifyFile(expiringPath, machine, new DateOnly(2026, 12, 31), state, publicPem);
            Assert.True(valid.IsValid, valid.Message);
            Assert.True(File.Exists(state));

            // 回拨 6 天：有效期授权被拒绝，不会因为把表调慢而"续命"。
            var rolledBack = MachineBindingVerifier.VerifyFile(expiringPath, machine, new DateOnly(2026, 12, 25), state, publicPem);
            Assert.False(rolledBack.IsValid);
            Assert.Equal(MachineLicenseValidationResult.ClockRollback, rolledBack.ReasonCode);

            // 永久授权不受时钟回拨影响。
            var permanent = MachineBindingVerifier.VerifyFile(permanentPath, machine, new DateOnly(2026, 12, 25), state, publicPem);
            Assert.True(permanent.IsValid, permanent.Message);

            // 正常前进到过期日之后：仍按 Expired 拒绝。
            var expired = MachineBindingVerifier.VerifyFile(expiringPath, machine, new DateOnly(2027, 1, 1), state, publicPem);
            Assert.False(expired.IsValid);
            Assert.Equal(MachineLicenseValidationResult.Expired, expired.ReasonCode);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VerifyAny_AcceptsLegacyOrStrengthenedMachineCode()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        string legacy = MachineCodeProvider.ComputeMachineCode("guid-123", "1A2B3C4D");
        string strengthened = MachineCodeProvider.ComputeMachineCodeV2("guid-123", "1A2B3C4D", "00112233445566778899AABBCCDDEEFF");
        string json = MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
        {
            MachineCode = legacy,
            IssuedAt = Today,
            ExpiresAt = null
        }, key);

        // 旧证绑定 V1 机器码：候选列表里同时带 V2 与 V1 时仍可通过。
        var accepted = MachineLicenseCodec.VerifyAny(json, new[] { strengthened, legacy }, publicPem, Today);
        Assert.True(accepted.IsValid, accepted.Message);

        // 只给 V2（例如完全不同主板的机器）则判不匹配。
        var mismatch = MachineLicenseCodec.VerifyAny(json, new[] { strengthened }, publicPem, Today);
        Assert.False(mismatch.IsValid);
        Assert.Equal(MachineLicenseValidationResult.MachineMismatch, mismatch.ReasonCode);

        // 新证绑定 V2：同样只用 V2 即可通过。
        string newJson = MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
        {
            MachineCode = strengthened,
            IssuedAt = Today,
            ExpiresAt = null
        }, key);
        var newAccepted = MachineLicenseCodec.VerifyAny(newJson, new[] { strengthened }, publicPem, Today);
        Assert.True(newAccepted.IsValid, newAccepted.Message);
    }

    // ── V3 机器码（在 V2 基础上加入 CPU / BIOS / 整机信息）──────────────────

    [Fact]
    public void MachineCodeV3_DependsOnCpuAndBiosFactors_AndFallsBackToV2WhenUuidMissing()
    {
        const string guid = "guid-123";
        const string volume = "1A2B3C4D";
        const string uuid = "00112233445566778899AABBCCDDEEFF";
        string v2 = MachineCodeProvider.ComputeMachineCodeV2(guid, volume, uuid);
        string v3 = MachineCodeProvider.ComputeMachineCodeV3(
            guid, volume, uuid, "Intel64 Family 6|GenuineIntel", "AMI", "5.011", "Lenovo", "ThinkCentre", "SN-001");
        string sameNormalized = MachineCodeProvider.ComputeMachineCodeV3(
            guid, volume, uuid, "  intel64   family 6|genuineintel ", "ami", "5.011", "lenovo", "thinkcentre", "sn-001");
        string diffCpu = MachineCodeProvider.ComputeMachineCodeV3(
            guid, volume, uuid, "AMD64 Family 25|AuthenticAMD", "AMI", "5.011", "Lenovo", "ThinkCentre", "SN-001");
        string diffBios = MachineCodeProvider.ComputeMachineCodeV3(
            guid, volume, uuid, "Intel64 Family 6|GenuineIntel", "AMI", "5.012", "Lenovo", "ThinkCentre", "SN-001");
        string diffSystem = MachineCodeProvider.ComputeMachineCodeV3(
            guid, volume, uuid, "Intel64 Family 6|GenuineIntel", "AMI", "5.011", "Lenovo", "ThinkCentre", "SN-002");

        Assert.Equal(v3, sameNormalized);
        Assert.NotEqual(v2, v3);
        Assert.NotEqual(v3, diffCpu);
        Assert.NotEqual(v3, diffBios);
        Assert.NotEqual(v3, diffSystem);
        Assert.Matches("^[0-9A-F]{4}(-[0-9A-F]{4}){4}$", v3);

        // 传入无效 SMBIOS UUID 时，V3 与 V2 一样退回 V1（V2 同样无法使用该 UUID）。
        Assert.Equal(
            MachineCodeProvider.ComputeMachineCodeV2(guid, volume, "00000000000000000000000000000000"),
            MachineCodeProvider.ComputeMachineCodeV3(
                guid, volume, "00000000000000000000000000000000", "CPU", "AMI", "5.011", "Lenovo", "PC", "SN"));
        Assert.Equal(
            MachineCodeProvider.ComputeMachineCode(guid, volume),
            MachineCodeProvider.ComputeMachineCodeV3(
                guid, volume, "00000000000000000000000000000000", "CPU", "AMI", "5.011", "Lenovo", "PC", "SN"));
    }

    [Fact]
    public void ExtractSmbiosInfo_ParsesBiosAndSystemStrings_WithRealStringSetLayout()
    {
        byte[] uuid = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        byte[] raw = BuildRawSmbiosWithStrings(uuid,
            biosVendor: "American Megatrends Inc.", biosVersion: "5.011",
            manufacturer: "LENOVO", product: "ThinkCentre M720", serial: "PF12345");

        SmbiosSystemInfo? info = MachineCodeProvider.ExtractSmbiosInfo(raw);
        Assert.NotNull(info);
        Assert.Equal("00112233445566778899AABBCCDDEEFF", info!.Uuid);
        Assert.Equal("American Megatrends Inc.", info.BiosVendor);
        Assert.Equal("5.011", info.BiosVersion);
        Assert.Equal("LENOVO", info.SystemManufacturer);
        Assert.Equal("ThinkCentre M720", info.SystemProduct);
        Assert.Equal("PF12345", info.SystemSerial);
        Assert.Equal(info.Uuid, MachineCodeProvider.ExtractSmbiosUuid(raw));
    }

    private static byte[] BuildRawSmbiosWithStrings(
        byte[] uuid, string biosVendor, string biosVersion,
        string manufacturer, string product, string serial)
    {
        var table = new List<byte>();
        // Type 0：len=0x18，4 个字符串索引 + 16 字节保留；字符串集 Vendor/Version/ReleaseDate。
        table.AddRange(new byte[] { 0, 0x18, 0, 0, 1, 2, 3, 0 });
        table.AddRange(new byte[16]);
        table.AddRange(Encoding.ASCII.GetBytes(biosVendor + "\0" + biosVersion + "\0" + "03/26/2026\0\0"));
        // Type 1：len=0x1B（27），Manufacturer/Product/Version/Serial 索引 + UUID + 唤醒类型等。
        table.AddRange(new byte[] { 1, 0x1B, 1, 0, 1, 2, 0, 3 });
        table.AddRange(uuid);
        table.AddRange(new byte[3]); // WakeUpType + SKU + Family 索引（占位）
        table.AddRange(Encoding.ASCII.GetBytes(manufacturer + "\0" + product + "\0" + serial + "\0\0"));
        table.AddRange(new byte[] { 127, 4, 0, 0, 0, 0 });

        var raw = new List<byte> { 2, 3, 2, 0 };
        raw.AddRange(BitConverter.GetBytes(table.Count));
        raw.AddRange(table);
        return raw.ToArray();
    }

    // ── 授权状态多副本 + HMAC 篡改检测 ────────────────────────────────────

    [Fact]
    public void ClockGuard_MultiPath_WritesAllCopies_AndDetectsTamperedCopyOrRollback()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ots-clock-multi-{Guid.NewGuid():N}");
        string a = Path.Combine(dir, "license-state.json");
        string b = Path.Combine(dir, "State", "license-clock.json");
        string[] paths = { a, b };
        var today = new DateOnly(2027, 1, 2);
        try
        {
            LicenseClockGuard.Record(today, paths, includeRegistry: false);
            Assert.True(File.Exists(a));
            Assert.True(File.Exists(b));
            var state = LicenseClockGuard.Resolve(today, paths, includeRegistry: false);
            Assert.Equal(today, state.LastSeen);
            Assert.False(state.RollbackDetected);
            Assert.False(state.TamperDetected);

            // 删除其中一份副本不能回退记录的日期。
            File.Delete(a);
            var oneLeft = LicenseClockGuard.Resolve(new DateOnly(2026, 12, 25), paths, includeRegistry: false);
            Assert.Equal(today, oneLeft.LastSeen);
            Assert.True(oneLeft.RollbackDetected);
            Assert.False(oneLeft.TamperDetected);

            // 写回后篡改一份副本：任何有效副本被篡改都会标记 TamperDetected。
            LicenseClockGuard.Record(today, paths, includeRegistry: false);
            string json = File.ReadAllText(b).Replace("2027-01-02", "2030-01-01");
            File.WriteAllText(b, json);
            var tampered = LicenseClockGuard.Resolve(new DateOnly(2027, 1, 2), paths, includeRegistry: false);
            Assert.True(tampered.TamperDetected);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VerifyFile_ExpiringLicense_RejectsTamperedStateCopy_ButPermanentIgnores()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        const string machine = "1111-2222-3333-4444-5555";
        string dir = Path.Combine(Path.GetTempPath(), $"ots-tamper-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string expiringPath = Path.Combine(dir, "expiring.json");
            File.WriteAllText(expiringPath, MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
            {
                MachineCode = machine,
                IssuedAt = new DateOnly(2026, 1, 1),
                ExpiresAt = new DateOnly(2027, 12, 31)
            }, key));
            string permanentPath = Path.Combine(dir, "permanent.json");
            File.WriteAllText(permanentPath, MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
            {
                MachineCode = machine,
                IssuedAt = new DateOnly(2026, 1, 1)
            }, key));
            string stateA = Path.Combine(dir, "license-state.json");
            string stateB = Path.Combine(dir, "State", "license-clock.json");
            var extra = new[] { stateB };
            var today = new DateOnly(2027, 1, 2);

            var first = MachineBindingVerifier.VerifyFile(
                expiringPath, machine, today, stateA, publicPem, additionalStatePaths: extra, useRegistryState: false);
            Assert.True(first.IsValid, first.Message);
            Assert.True(File.Exists(stateB));

            // 篡改其中一个副本：有效期授权 fail-closed，返回 StateTampered。
            File.WriteAllText(stateB, "{broken json");
            var tampered = MachineBindingVerifier.VerifyFile(
                expiringPath, machine, today, stateA, publicPem, additionalStatePaths: extra, useRegistryState: false);
            Assert.False(tampered.IsValid);
            Assert.Equal(MachineLicenseValidationResult.StateTampered, tampered.ReasonCode);

            // 永久授权不受状态篡改影响。
            var permanent = MachineBindingVerifier.VerifyFile(
                permanentPath, machine, today, stateA, publicPem, additionalStatePaths: extra, useRegistryState: false);
            Assert.True(permanent.IsValid, permanent.Message);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LicenseGuard_RevalidatesAtRuntime_AndFailsWhenLicenseRemovedOrTampered()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicPem = key.ExportSubjectPublicKeyInfoPem();
        string machine = MachineCodeProvider.GetLocalCandidateCodes()[0];
        string dir = Path.Combine(Path.GetTempPath(), $"ots-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string licensePath = Path.Combine(dir, "license.json");
            File.WriteAllText(licensePath, MachineLicenseCodec.CreateSignedLicense(new MachineLicensePayload
            {
                MachineCode = machine,
                IssuedAt = new DateOnly(2026, 1, 1),
                ExpiresAt = new DateOnly(2099, 12, 31)
            }, key));
            string statePath = Path.Combine(dir, "license-state.json");
            LicenseGuard.Configure(new LicenseGuardOptions
            {
                LicensePath = licensePath,
                StatePaths = new[] { statePath },
                UseRegistryState = false,
                PublicKeyPem = publicPem
            });

            Assert.True(LicenseGuard.Check(out var ok), ok.Message);
            Assert.True(File.Exists(statePath));

            // 运行中删除授权文件：下一次巡检/操作闸门立即失败。
            File.Delete(licensePath);
            Assert.False(LicenseGuard.Check(out var missing));
            Assert.Equal(MachineLicenseValidationResult.Missing, missing.ReasonCode);
        }
        finally
        {
            LicenseGuard.Reset();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
