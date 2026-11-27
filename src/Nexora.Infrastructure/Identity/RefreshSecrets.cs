using System.Security.Cryptography;
using System.Text;

namespace Nexora.Infrastructure.Identity;

/// <summary>
/// Refresh token = 64 random bytes (512 bits). Only SHA-256 of it is stored.
/// A fast hash is correct here: the secret is random and high-entropy, so there is nothing to brute-force
/// (slow password hashes such as PBKDF2 protect low-entropy human passwords, which is a different problem).
/// </summary>
public static class RefreshSecrets
{
    public static string NewRaw() => ToBase64Url(RandomNumberGenerator.GetBytes(64));

    public static string Hash(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();   // 64 chars, fits nvarchar(200)

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

