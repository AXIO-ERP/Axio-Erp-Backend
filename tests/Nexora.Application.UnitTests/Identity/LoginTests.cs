using FluentAssertions;
using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Commands;
using Nexora.Domain.Identity;
using static Nexora.Domain.Identity.Permissions;
using static Nexora.Domain.Identity.Permissions.RoleNames;

namespace Nexora.Application.UnitTests.Identity;

public class LoginTests
{
    private static readonly DateTime Now = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Now);
    private readonly FakeUsers _users = new();
    private readonly InMemoryRefreshTokens _refreshTokens = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly FakePermissionChecker _permissions = new();
    private readonly AuditScope _audit = new();

    // In production the AuditBehavior opens the scope from the command's [Auditable] attribute. Calling a handler directly skips the pipeline, so the test opens it.
    public LoginTests() => _audit.Begin("User.LoggedIn");

    private LoginCommandHandler Sut => new(_users, _permissions, new FakeEmployeeResolver(), new FakeTokenService(_clock),
        _refreshTokens, _uow, _audit, new FakeRequestContext(), new AuthSettings(), _clock);

    [Fact]
    public async Task Valid_credentials_return_both_tokens_and_a_profile_with_permissions()
    {
        var account = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);
        _permissions.Granted.Add(Permissions.Sales.OrderRead);
        var result = await Sut.Handle(new LoginCommand("ali@nexora.test", "Correct-Horse-9!"), CancellationToken.None);

        result.AccessToken.Should().Be($"access-for-{account.Id}");
        result.RefreshToken.Should().Be("raw-new-1");
        result.RefreshTokenExpiresAtUtc.Should().Be(Now.AddDays(7));
        result.Profile.Permissions.Should().Equal(Permissions.Sales.OrderRead);
        _uow.SaveCount.Should().Be(1);                                            // ONE commit
    }

    [Fact]
    public async Task Only_the_hash_of_the_refresh_token_is_stored_and_the_ip_is_recorded()
    {
        _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);

        var result = await Sut.Handle(new LoginCommand("ali@nexora.test", "Correct-Horse-9!"), CancellationToken.None);

        _refreshTokens.Items.Should().HaveCount(1);
        _refreshTokens.Items[0].TokenHash.Should().Be("hash-" + result.RefreshToken).And.NotBe(result.RefreshToken);
        _refreshTokens.Items[0].CreatedByIp.Should().Be("10.0.0.9");
    }

    [Fact]
    public async Task Login_queues_an_audit_row_for_the_same_commit()
    {
        var account = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);

        await Sut.Handle(new LoginCommand("ali@nexora.test", "Correct-Horse-9!"), CancellationToken.None);

        _audit.Explicit.Should().HaveCount(1);
        _audit.Explicit[0].EntityId.Should().Be(account.Id.ToString());
        _audit.Explicit[0].ActorId.Should().Be(account.Id);                       // the caller is anonymous until now
    }

    [Fact]
    public async Task The_email_is_trimmed_and_lower_cased_before_lookup()
    {
        _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);

        await Sut.Handle(new LoginCommand("  ALI@Nexora.TEST ", "Correct-Horse-9!"), CancellationToken.None);

        _users.LastEmailChecked.Should().Be("ali@nexora.test");
    }

    [Fact]
    public async Task A_wrong_password_is_a_401_and_changes_nothing()
    {
        _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);

        var act = () => Sut.Handle(new LoginCommand("ali@nexora.test", "nope"), CancellationToken.None);

        (await act.Should().ThrowAsync<UnauthorizedException>()).Which.Code.Should().Be("INVALID_CREDENTIALS");
        _uow.SaveCount.Should().Be(0);
        _refreshTokens.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Unknown_email_wrong_password_and_deactivated_account_are_indistinguishable()
    {
        var account = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);
        _users.Inactive.Add(account.Id);

        var unknown = await Capture(new LoginCommand("ghost@nexora.test", "whatever"));
        var wrongPassword = await Capture(new LoginCommand("ali@nexora.test", "wrong"));
        var deactivated = await Capture(new LoginCommand("ali@nexora.test", "Correct-Horse-9!"));

        wrongPassword.Message.Should().Be(unknown.Message);
        deactivated.Message.Should().Be(unknown.Message);                         // never reveal which e-mails exist
        deactivated.Code.Should().Be("INVALID_CREDENTIALS");
    }

    [Fact]
    public async Task A_locked_account_says_so()
    {
        var account = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);
        _users.Locked.Add(account.Id);

        var error = await Capture(new LoginCommand("ali@nexora.test", "Correct-Horse-9!"));

        error.Code.Should().Be("ACCOUNT_LOCKED");
    }

    private async Task<UnauthorizedException> Capture(LoginCommand command)
    {
        try { await Sut.Handle(command, CancellationToken.None); }
        catch (UnauthorizedException ex) { return ex; }
        throw new InvalidOperationException("Expected UnauthorizedException");
    }
}