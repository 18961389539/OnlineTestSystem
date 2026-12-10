using OnlineTestSystem.Core.Services;

namespace OnlineTestSystem.Tests;

public class PasswordHasherTests
{
    // 12 字节盐（base64 后 16 字符）与 20 字节哈希（base64 后 28 字符），
    // 长度按当前 PasswordHasher 的下限构造，避免测试依赖随机值。
    private const string ValidSaltB64 = "AAECAwQFBgcICQoL";
    private const string ValidHashB64 = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYX";

    [Fact]
    public void Hash_ThenVerify_RoundTrips()
    {
        string stored = PasswordHasher.Hash("S3cret!");

        Assert.True(PasswordHasher.IsHashed(stored));
        Assert.True(PasswordHasher.Verify("S3cret!", stored));
        Assert.False(PasswordHasher.Verify("s3cret!", stored));
        Assert.False(PasswordHasher.Verify("S3cret", stored));
    }

    /// <summary>
    /// 回归：哈希段为空时曾经直接返回 true —— Convert.FromBase64String("") 返回零长度数组，
    /// Pbkdf2(outputLength: 0) 也返回零长度数组，FixedTimeEquals(空, 空) 恒为 true，
    /// 等价于「任意口令都能登录」。这个用例锁死修复。
    /// </summary>
    [Fact]
    public void Verify_RejectsEmptyHashSegment()
    {
        string stored = $"PBKDF2$100000${ValidSaltB64}$";

        Assert.False(PasswordHasher.Verify("任意密码", stored));
        Assert.False(PasswordHasher.Verify(string.Empty, stored));
    }

    [Fact]
    public void Verify_RejectsEmptySaltSegment()
    {
        string stored = $"PBKDF2$100000$${ValidHashB64}";

        Assert.False(PasswordHasher.Verify("任意密码", stored));
    }

    [Theory]
    [InlineData("PBKDF2$1000$")]        // 迭代次数低于下限
    [InlineData("PBKDF2$999999999$")]   // 迭代次数高于上限（否则一次登录可拖死 UI 线程）
    [InlineData("PBKDF2$0$")]
    [InlineData("PBKDF2$-1$")]
    [InlineData("PBKDF2$abc$")]
    public void Verify_RejectsOutOfRangeIterations(string prefix)
    {
        string stored = $"{prefix}{ValidSaltB64}${ValidHashB64}";

        Assert.False(PasswordHasher.Verify("任意密码", stored));
    }

    [Fact]
    public void Verify_RejectsMalformedBase64()
    {
        Assert.False(PasswordHasher.Verify("pwd", "PBKDF2$100000$not-base64!!$" + ValidHashB64));
        Assert.False(PasswordHasher.Verify("pwd", "PBKDF2$100000$" + ValidSaltB64 + "$not-base64!!"));
        Assert.False(PasswordHasher.Verify("pwd", "PBKDF2$100000$" + ValidSaltB64)); // 段数不足
    }

    [Fact]
    public void Verify_FallsBackToLegacyPlaintextComparison()
    {
        // 升级前的历史数据是明文；迁移期间仍需能登录。
        Assert.True(PasswordHasher.Verify("123456", "123456"));
        Assert.False(PasswordHasher.Verify("123456", "1234567"));
        Assert.False(PasswordHasher.Verify("123456", string.Empty));
    }

    /// <summary>
    /// 新口令原样保存：首尾空格是口令的一部分，不再被静默裁掉。
    /// 同时保证存量口令（旧版本 Trim 后派生的哈希）仍可用去空格形式登录。
    /// </summary>
    [Fact]
    public void Hash_PreservesSurroundingWhitespace_AndKeepsLegacyTrimCompatibility()
    {
        string storedNew = PasswordHasher.Hash(" pass ");
        Assert.True(PasswordHasher.Verify(" pass ", storedNew));
        Assert.False(PasswordHasher.Verify("pass", storedNew));

        // 模拟旧版本：存的是 Trim 后的口令派生值
        string storedLegacy = PasswordHasher.Hash("pass");
        Assert.True(PasswordHasher.Verify("pass", storedLegacy));
        Assert.True(PasswordHasher.Verify("  pass  ", storedLegacy)); // 兼容分支
    }

    [Fact]
    public void Verify_HandlesNullAndEmptyInputsSafely()
    {
        Assert.False(PasswordHasher.Verify("pwd", null!));
        Assert.False(PasswordHasher.Verify(null!, "anything"));
        Assert.False(PasswordHasher.Verify(string.Empty, string.Empty));
        Assert.False(PasswordHasher.IsHashed(null));
        Assert.False(PasswordHasher.IsHashed(string.Empty));
    }

    [Fact]
    public void Hash_ProducesValueWithinStoredColumnWidth()
    {
        // password 列宽 64 字符；参数升级到 16B 盐 + 32B 哈希后会长到 83 字符，必须先扩列宽。
        string stored = PasswordHasher.Hash("any");

        Assert.True(stored.Length <= 64, $"哈希长度 {stored.Length} 超过列宽 64");
        Assert.StartsWith("PBKDF2$100000$", stored);
    }
}
