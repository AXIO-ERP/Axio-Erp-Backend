using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

public class RefreshTokenTests
{
    private static readonly DateTime T0 = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Life = TimeSpan.FromDays(7);
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);
    private static readonly Guid UserId = Guid.NewGuid();

    private static RefreshToken Issue(string hash = "hashA") => RefreshToken.Issue(UserId, hash, T0, Life, "10.0.0.1");

    [Fact]
    public void A_new_token_is_active_until_its_lifetime_ends()
    {
        var token = Issue();

        token.Evaluate(T0, Grace).Should().Be(RefreshTokenState.Active);
        token.Evaluate(T0 + Life - TimeSpan.FromSeconds(1), Grace).Should().Be(RefreshTokenState.Active);
        token.Evaluate(T0 + Life, Grace).Should().Be(RefreshTokenState.Expired);
    }

    [Fact]
    public void Rotation_revokes_the_old_token_and_links_it_to_its_successor()
    {
        var old = Issue();

        var next = old.RotateTo("hashB", T0.AddMinutes(14), Life, "10.0.0.2");

        old.RevokedAtUtc.Should().Be(T0.AddMinutes(14));
        old.ReplacedByTokenId.Should().Be(next.Id);
        next.UserId.Should().Be(UserId);
        next.Evaluate(T0.AddMinutes(14), Grace).Should().Be(RefreshTokenState.Active);
    }

    [Fact]
    public void Presenting_a_rotated_token_within_the_grace_window_is_a_race_not_theft()
    {
        var old = Issue();
        old.RotateTo("hashB", T0.AddMinutes(14), Life, null);

        old.Evaluate(T0.AddMinutes(14).AddSeconds(5), Grace).Should().Be(RefreshTokenState.RotatedWithinGrace);
    }

    [Fact]
    public void Presenting_a_rotated_token_after_the_grace_window_is_reuse()
    {
        var old = Issue();
        old.RotateTo("hashB", T0.AddMinutes(14), Life, null);

        old.Evaluate(T0.AddMinutes(14).AddSeconds(11), Grace).Should().Be(RefreshTokenState.ReuseDetected);
    }

    [Fact]
    public void A_token_can_be_redeemed_only_once()
    {
        var old = Issue();
        old.RotateTo("hashB", T0.AddMinutes(14), Life, null);

        var act = () => old.RotateTo("hashC", T0.AddMinutes(20), Life, null);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("REFRESH_TOKEN_NOT_ACTIVE");
    }

    [Fact]
    public void An_expired_token_cannot_be_rotated()
    {
        var token = Issue();

        var act = () => token.RotateTo("hashB", T0 + Life, Life, null);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("REFRESH_TOKEN_NOT_ACTIVE");
    }

    [Fact]
    public void Logout_revokes_without_a_successor_and_keeps_the_first_timestamp()
    {
        var token = Issue();

        token.Revoke(T0.AddMinutes(1));
        token.Revoke(T0.AddMinutes(9));

        token.RevokedAtUtc.Should().Be(T0.AddMinutes(1));
        token.Evaluate(T0.AddHours(1), Grace).Should().Be(RefreshTokenState.Revoked);   // no successor: nothing to cascade
    }

    [Fact]
    public void Revoking_the_chain_kills_every_live_descendant_and_is_idempotent()
    {
        var a = Issue();
        var b = a.RotateTo("hashB", T0.AddMinutes(14), Life, null);
        var c = b.RotateTo("hashC", T0.AddMinutes(28), Life, null);
        var store = new Dictionary<Guid, RefreshToken> { [a.Id] = a, [b.Id] = b, [c.Id] = c };

        var revoked = RefreshTokenChain.RevokeDescendants(a, id => store.GetValueOrDefault(id), T0.AddHours(1));

        revoked.Should().Be(1);                                   // b was already revoked by its own rotation
        c.RevokedAtUtc.Should().Be(T0.AddHours(1));
        b.RevokedAtUtc.Should().Be(T0.AddMinutes(28));            // history is not rewritten
        RefreshTokenChain.RevokeDescendants(a, id => store.GetValueOrDefault(id), T0.AddHours(2)).Should().Be(0);
    }

    [Fact]
    public void An_empty_hash_or_a_zero_lifetime_is_rejected()
    {
        FluentActions.Invoking(() => RefreshToken.Issue(UserId, " ", T0, Life, null)).Should().Throw<DomainException>();
        FluentActions.Invoking(() => RefreshToken.Issue(UserId, "h", T0, TimeSpan.Zero, null)).Should().Throw<DomainException>();
    }
}