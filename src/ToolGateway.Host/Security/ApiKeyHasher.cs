using System.Security.Cryptography;
using System.Text;

namespace ToolGateway.Host.Security;

/// <summary>
/// Generates gateway API keys and verifies presented keys against stored SHA-256 hashes.
/// </summary>
/// <remarks>
/// Keys carry 256 bits of randomness, so a single unsalted SHA-256 is sufficient: the hash is
/// not brute-forceable, and a fast hash keeps per-request verification cheap.
/// </remarks>
public static class ApiKeyHasher
{
    /// <summary>Prefix that identifies a gateway API key.</summary>
    public const string KeyPrefix = "tgk_";

    private const int KeyBytes = 32;

    /// <summary>Creates a new random API key with the <see cref="KeyPrefix"/>.</summary>
    public static string GenerateKey()
    {
        Span<byte> buffer = stackalloc byte[KeyBytes];
        RandomNumberGenerator.Fill(buffer);
        return KeyPrefix + Convert.ToHexStringLower(buffer);
    }

    /// <summary>Returns the lowercase hex SHA-256 hash of <paramref name="key"/>.</summary>
    /// <exception cref="ArgumentException">The key is null or whitespace.</exception>
    public static string Hash(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    /// <summary>True when <paramref name="value"/> looks like a gateway API key.</summary>
    public static bool IsGatewayKey(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(KeyPrefix, StringComparison.Ordinal);

    /// <summary>True when <paramref name="hash"/> is a well-formed lowercase hex SHA-256 digest.</summary>
    public static bool IsValidHash(string? hash) =>
        hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>
    /// Compares a presented key with a stored hash in constant time.
    /// Returns false for malformed input instead of throwing.
    /// </summary>
    public static bool Verify(string? presentedKey, string? storedHash)
    {
        if (string.IsNullOrWhiteSpace(presentedKey) || !IsValidHash(storedHash))
            return false;

        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(presentedKey));
        var expected = Convert.FromHexString(storedHash!);
        return CryptographicOperations.FixedTimeEquals(presented, expected);
    }
}
