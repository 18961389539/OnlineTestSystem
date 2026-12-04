using System.Security.Cryptography;

namespace OnlineTestSystem.Core.Services;

public static class PasswordHasher
{
    private const int Iterations = 100_000;
    private const int SaltSize = 12; // 16 base64 chars
    private const int HashSize = 20; // 28 base64 chars -> total 59 chars <= 64
    private const string Prefix = "PBKDF2";

    public static bool IsHashed(string? storedValue)
        => !string.IsNullOrEmpty(storedValue) && storedValue.StartsWith(Prefix + "$", StringComparison.Ordinal);

    public static string Hash(string plainPassword)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(plainPassword.Trim(), salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string plainPassword, string storedValue)
    {
        var trimmed = plainPassword.Trim();
        if (!IsHashed(storedValue))
        {
            return string.Equals(trimmed, storedValue, StringComparison.Ordinal);
        }

        var parts = storedValue.Split('$');
        if (parts.Length != 4 || !int.TryParse(parts[1], out int iterations) || iterations <= 0)
            return false;

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(trimmed, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
