using System.Security.Cryptography;
using System.Text;

namespace OnlineTestSystem.Core.Services;

public static class PasswordHasher
{
    /// <summary>当前生成哈希用的迭代次数。</summary>
    private const int Iterations = 100_000;

    /// <summary>
    /// 可接受的迭代次数区间。存量哈希都是 <see cref="Iterations"/>，区间只用于拒绝
    /// 被篡改或写入异常的存储值：下限太低的哈希等于明文（几次 SHA256 暴力可破），
    /// 上限太高的哈希会让一次登录把 UI 线程占满（实测 500 万次约 400ms，20 亿次约 44 小时）。
    /// </summary>
    private const int MinIterations = 10_000;
    private const int MaxIterations = 1_000_000;

    /// <summary>盐值长度下限（base64 后 16 字符）。当前 12 字节，为将来升到 16 字节预留。</summary>
    private const int SaltSize = 12; // 16 base64 chars

    /// <summary>哈希长度下限（base64 后 28 字符）。当前 20 字节，为将来升到 32 字节预留。</summary>
    /// <remarks>
    /// 这两个值用于“不足即拒绝”的下限校验，所以升级参数后存量哈希仍然能通过，
    /// 可以按登录时逐步重算的方式平滑迁移，不必一次性重置全厂口令。
    /// 注意：升级到 16 字节盐 + 32 字节哈希后存储串需要 83 字符，超过 password 列当前的 64 字符宽度，
    /// 到时必须同步扩列宽（新增迁移），否则截断会让所有哈希失效。
    /// </remarks>
    private const int HashSize = 20; // 28 base64 chars -> total 59 chars <= 64

    private const string Prefix = "PBKDF2";

    public static bool IsHashed(string? storedValue)
        => !string.IsNullOrEmpty(storedValue) && storedValue.StartsWith(Prefix + "$", StringComparison.Ordinal);

    /// <summary>
    /// 生成哈希。**不再 Trim 口令**：首尾空格是用户口令的一部分，
    /// 静默裁剪会让「用户以为的口令」和「系统实际比较的口令」不一致。
    /// </summary>
    public static string Hash(string plainPassword)
    {
        ArgumentNullException.ThrowIfNull(plainPassword);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(plainPassword, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string plainPassword, string storedValue)
    {
        if (plainPassword == null || string.IsNullOrEmpty(storedValue)) return false;

        // 旧的明文存储（升级到 PBKDF2 之前的历史数据）。用恒定时间比较，
        // 避免逐字符短路退出泄漏「已经匹配了多少位前缀」。
        // 这里的 Trim 回退同样只为兼容旧版本行为，不是给新口令用的。
        if (!IsHashed(storedValue))
        {
            if (FixedTimeEquals(plainPassword, storedValue)) return true;
            string legacy = plainPassword.Trim();
            return legacy.Length != plainPassword.Length && FixedTimeEquals(legacy, storedValue);
        }

        if (TryVerifyHashed(plainPassword, storedValue)) return true;

        // 兼容存量口令：旧版本 Hash() 会先 Trim 再派生，所以库里存的实际是去首尾空白的版本。
        // 只为「输入带空白且原样比不过」这一种情况回退一次，正常登录路径没有额外开销。
        // 这一分支在存量账号全部改过一次口令后可删除。
        string trimmed = plainPassword.Trim();
        return trimmed.Length != plainPassword.Length && TryVerifyHashed(trimmed, storedValue);
    }

    private static bool TryVerifyHashed(string plainPassword, string storedValue)
    {
        var parts = storedValue.Split('$');
        if (parts.Length != 4) return false;

        if (!int.TryParse(parts[1], out int iterations)
            || iterations < MinIterations
            || iterations > MaxIterations)
            return false;

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);

            // 关键边界：空段不会抛异常——Convert.FromBase64String("") 返回零长度数组，
            // Pbkdf2 的 outputLength=0 同样返回零长度数组，FixedTimeEquals(空, 空) 为 true，
            // 于是「任意口令 + PBKDF2$100000$<合法盐>$」就能通过认证。
            // 必须在派生之前把不足长度的盐/哈希直接判失败。
            if (salt.Length < SaltSize || expected.Length < HashSize) return false;

            var actual = Rfc2898DeriveBytes.Pbkdf2(plainPassword, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            // base64 段非法
            return false;
        }
    }

    /// <summary>字符串恒定时间比较。长度不同会立刻返回 false，长度本身不属于秘密。</summary>
    private static bool FixedTimeEquals(string left, string right)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left),
            Encoding.UTF8.GetBytes(right));
}
