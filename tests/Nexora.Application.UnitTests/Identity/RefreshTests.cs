using FluentAssertions;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;
using Nexora.Application.Identity.Commands;
using Nexora.Domain.Identity;
using static Nexora.Domain.Identity.Permissions;
using static Nexora.Domain.Identity.Permissions.RoleNames;

namespace Nexora.Application.UnitTests.Identity;

/// <summary>Rotation with reuse detection (design 13.2): the security core of Week 2.</summary>
public class RefreshTests
{
    private static readonly DateTime Now = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Life = TimeSpan.FromDays(7);

    private readonly FakeClock _clock = new(Now);
    private readonly FakeUsers _users = new();
    private readonly InMemoryRefreshTokens _store = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserAccount _ali;

    public RefreshTests() => _ali = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);

    private RefreshCommandHandler Sut => new(_store, _users, new FakePermissionChecker(), new FakeEmployeeResolver(),
        new FakeTokenService(_clock), _uow, new FakeRequestContext(), new AuthSettings(), _clock);

    /// <summary>Puts a token in the store as if /login had issued it earlier. The caller "holds" the raw value <c>raw-{name}</c>.</summary>
    private RefreshToken Issued(string name, DateTime? at = null) =>
        Add(RefreshToken.Issue(_ali.Id, "hash-raw-" + name, at ?? Now, Life, "10.0.0.1"));

    private RefreshToken Add(RefreshToken token) { _store.Add(token); return token; }

    private Task<AuthResult> Refresh(string name) => Sut.Handle(new RefreshCommand("raw-" + name), CancellationToken.None);

    private async Task<UnauthorizedException> RefreshExpectingFailure(string name)
    {
        try { await Refresh(name); }
        catch (UnauthorizedException ex) { return ex; }
        throw new InvalidOperationException("Expected UnauthorizedException");
    }

    [Fact]
    public async Task Redeeming_an_active_token_returns_a_new_pair_and_rotates_in_one_commit()
    {
        var first = Issued("A");
        _clock.Now = Now.AddMinutes(14);

        var result = await Refresh("A");

        result.RefreshToken.Should().Be("raw-new-1");
        result.AccessToken.Should().Be($"access-for-{_ali.Id}");
        first.RevokedAtUtc.Should().Be(Now.AddMinutes(14));
        _store.Items.Should().HaveCount(2);
        var second = _store.Items.Single(t => t.Id == first.ReplacedByTokenId);
        second.TokenHash.Should().Be("hash-raw-new-1");
        second.ExpiresAtUtc.Should().Be(Now.AddMinutes(14) + Life);               // a fresh 7 days from the rotation
        _uow.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task An_unknown_token_is_rejected()
    {
        var error = await RefreshExpectingFailure("never-issued");

        error.Code.Should().Be("REFRESH_TOKEN_INVALID");
        _uow.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task An_expired_token_is_rejected_without_side_effects()
    {
        var token = Issued("A");
        _clock.Now = Now + Life;

        var error = await RefreshExpectingFailure("A");

        error.Code.Should().Be("REFRESH_TOKEN_INVALID");
        token.RevokedAtUtc.Should().BeNull();
        _store.Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task A_logged_out_token_is_rejected_and_does_not_trigger_the_theft_response()
    {
        var token = Issued("A");
        token.Revoke(Now.AddMinutes(1));
        _clock.Now = Now.AddHours(1);

        var error = await RefreshExpectingFailure("A");

        error.Code.Should().Be("REFRESH_TOKEN_INVALID");
        _uow.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task Replaying_a_just_rotated_token_inside_the_grace_window_is_a_race_so_nothing_is_revoked()
    {
        Issued("A");
        _clock.Now = Now.AddMinutes(14);
        await Refresh("A");                                                       // tab 1 wins
        var saves = _uow.SaveCount;
        _clock.Now = Now.AddMinutes(14).AddSeconds(3);                            // tab 2 arrives 3 s later with the old cookie

        var error = await RefreshExpectingFailure("A");

        error.Code.Should().Be("REFRESH_TOKEN_INVALID");
        _store.Items.Last().RevokedAtUtc.Should().BeNull("the legitimate successor must survive a harmless race");
        _uow.SaveCount.Should().Be(saves);
    }

    [Fact]
    public async Task Replaying_a_rotated_token_after_the_grace_window_revokes_the_whole_chain()
    {
        Issued("A");
        _clock.Now = Now.AddMinutes(14);
        await Refresh("A");                                                       // A → new-1
        _clock.Now = Now.AddMinutes(28);
        await Refresh("new-1");                                                   // new-1 → new-2 (the live token)
        var live = _store.Items.Last();
        live.RevokedAtUtc.Should().BeNull();
        var savesBefore = _uow.SaveCount;

        _clock.Now = Now.AddMinutes(30);                                          // the thief replays A, two minutes later
        var error = await RefreshExpectingFailure("A");

        error.Code.Should().Be("REFRESH_TOKEN_REUSED");
        live.RevokedAtUtc.Should().Be(Now.AddMinutes(30));                        // the token the user held is dead too
        _uow.SaveCount.Should().Be(savesBefore + 1, "the revocation is committed BEFORE the 401 is thrown");
    }

    [Fact]
    public async Task Chain_revocation_never_touches_another_users_tokens()
    {
        var other = _users.Add("sara@nexora.test", "Correct-Horse-9!", RoleNames.Finance);
        var othersToken = Add(RefreshToken.Issue(other.Id, "hash-raw-S", Now, Life, null));
        Issued("A");
        _clock.Now = Now.AddMinutes(14);
        await Refresh("A");
        _clock.Now = Now.AddMinutes(30);

        await RefreshExpectingFailure("A");

        othersToken.RevokedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task A_deactivated_user_cannot_refresh_and_the_token_is_revoked()
    {
        var token = Issued("A");
        _users.Inactive.Add(_ali.Id);

        var error = await RefreshExpectingFailure("A");

        error.Code.Should().Be("REFRESH_TOKEN_INVALID");
        token.RevokedAtUtc.Should().NotBeNull();
        _store.Items.Should().HaveCount(1, "no successor is issued");
    }

    [Fact]
    public async Task Losing_a_concurrent_redeem_race_is_a_401_not_a_500()
    {
        Issued("A");
        _uow.ConflictOnNextSave = true;                                           // the other request's UPDATE matched the row first

        var error = await RefreshExpectingFailure("A");

        error.Code.Should().Be("REFRESH_TOKEN_INVALID");
    }
}