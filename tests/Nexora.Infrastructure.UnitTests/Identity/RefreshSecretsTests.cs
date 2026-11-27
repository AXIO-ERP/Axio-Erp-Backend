using System.Security.Cryptography;
using System.Text;

using FluentAssertions;

using Nexora.Infrastructure.Identity;

namespace Nexora.Infrastructure.UnitTests.Identity;

public class RefreshSecretsTests
{
    [Fact]
    public void NewRaw_is_url_safe_and_carries_512_bits()
    {
        var raw = RefreshSecrets.NewRaw();

        raw.Should().NotContain("+").And.NotContain("/").And.NotContain("=");   // cookie- and URL-safe
        Convert.FromBase64String(Pad(raw.Replace('-', '+').Replace('_', '/'))).Should().HaveCount(64);
    }

    [Fact]
    public void NewRaw_never_repeats()
    {
        var values = Enumerable.Range(0, 2000).Select(_ => RefreshSecrets.NewRaw()).ToList();
        values.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Hash_is_lowercase_sha256_hex_and_fits_the_column()
    {
        var hash = RefreshSecrets.Hash("any-token");

        hash.Should().HaveLength(64);                                           // nvarchar(200) in Schema v2 is plenty
        hash.Should().Be(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("any-token"))).ToLowerInvariant());
    }

    [Fact]
    public void Hash_is_deterministic_and_never_equals_the_raw_secret()
    {
        var raw = RefreshSecrets.NewRaw();

        RefreshSecrets.Hash(raw).Should().Be(RefreshSecrets.Hash(raw));        // lookup by hash works
        RefreshSecrets.Hash(raw).Should().NotBe(raw);                           // the database never holds the usable token
        RefreshSecrets.Hash(raw).Should().NotBe(RefreshSecrets.Hash(RefreshSecrets.NewRaw()));
    }

    private static string Pad(string s) => s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
}