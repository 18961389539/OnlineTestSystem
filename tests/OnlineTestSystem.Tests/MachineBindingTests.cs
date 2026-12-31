using System.Security.Cryptography;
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
}
