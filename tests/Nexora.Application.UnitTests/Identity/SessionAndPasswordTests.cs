using FluentAssertions;
using FluentValidation;
using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Identity.Abstractions;
using Nexora.Application.Identity.Commands;
using Nexora.Application.Identity.Queries;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;
using static Nexora.Domain.Identity.Permissions;
using static Nexora.Domain.Identity.Permissions.RoleNames;

namespace Nexora.Application.UnitTests.Identity;

public class SessionAndPasswordTests
{
    private static readonly DateTime Now = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Life = TimeSpan.FromDays(7);

    private readonly FakeClock _clock = new(Now);
    private readonly FakeUsers _users = new();
    private readonly InMemoryRefreshTokens _store = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly AuditScope _audit = new();
    private readonly UserAccount _ali;

    public SessionAndPasswordTests()
    {
        _ali = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);
        _audit.Begin("Test.Action");                              // normally opened by the AuditBehavior
    }

    private RefreshToken Issued(string name) { var t = RefreshToken.Issue(_ali.Id, "hash-raw-" + name, Now, Life, null); _store.Add(t); return t; }

    [Fact]
    public async Task Logout_revokes_the_presented_token_and_is_idempotent()
    {
        var token = Issued("A");
        var sut = new LogoutCommandHandler(_store, new FakeTokenService(_clock), _uow, _audit, _clock);

        await sut.Handle(new LogoutCommand("raw-A"), CancellationToken.None);
        var firstRevocation = token.RevokedAtUtc;
        _clock.Now = Now.AddHours(1);
        await sut.Handle(new LogoutCommand("raw-A"), CancellationToken.None);

        firstRevocation.Should().Be(Now);
        token.RevokedAtUtc.Should().Be(Now, "the second logout changes nothing");
        _uow.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task Logout_with_no_or_unknown_token_is_still_a_success()
    {
        var sut = new LogoutCommandHandler(_store, new FakeTokenService(_clock), _uow, _audit, _clock);

        await sut.Handle(new LogoutCommand(null), CancellationToken.None);
        await sut.Handle(new LogoutCommand("raw-never-issued"), CancellationToken.None);

        _uow.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task Logout_all_revokes_every_active_token_of_the_caller_only()
    {
        var a = Issued("A");
        var b = Issued("B");
        var other = _users.Add("sara@nexora.test", "x", RoleNames.Finance);
        var theirs = RefreshToken.Issue(other.Id, "hash-raw-S", Now, Life, null);
        _store.Add(theirs);
        var sut = new LogoutAllCommandHandler(new FakeCurrentUser(_ali.Id), _store, _uow, _audit, _clock);

        await sut.Handle(new LogoutAllCommand(), CancellationToken.None);

        a.RevokedAtUtc.Should().NotBeNull();
        b.RevokedAtUtc.Should().NotBeNull();
        theirs.RevokedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task Changing_the_password_ends_every_session()
    {
        var a = Issued("A");
        var b = Issued("B");
        var sut = new ChangePasswordCommandHandler(new FakeCurrentUser(_ali.Id), _users, _store, _uow, _audit, _clock);

        await sut.Handle(new ChangePasswordCommand("Correct-Horse-9!", "Another-Passw0rd!"), CancellationToken.None);

        a.RevokedAtUtc.Should().NotBeNull();
        b.RevokedAtUtc.Should().NotBeNull();
        _audit.Explicit.Should().HaveCount(1);                                    // an audit row, but never the password or its hash
    }

    [Fact]
    public async Task A_wrong_current_password_is_a_field_error_and_keeps_the_sessions()
    {
        var a = Issued("A");
        _users.NextPasswordChange = new PasswordChangeResult(PasswordChangeStatus.WrongCurrentPassword, []);
        var sut = new ChangePasswordCommandHandler(new FakeCurrentUser(_ali.Id), _users, _store, _uow, _audit, _clock);

        var act = () => sut.Handle(new ChangePasswordCommand("wrong", "Another-Passw0rd!"), CancellationToken.None);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Single().PropertyName.Should().Be("CurrentPassword");
        a.RevokedAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task A_password_rejected_by_the_policy_comes_back_as_a_400_with_identitys_message()
    {
        _users.NextPasswordChange = new PasswordChangeResult(PasswordChangeStatus.Rejected, [new FieldError("Password", "Passwords must be at least 10 characters.")]);
        var sut = new ChangePasswordCommandHandler(new FakeCurrentUser(_ali.Id), _users, _store, _uow, _audit, _clock);

        var act = () => sut.Handle(new ChangePasswordCommand("Correct-Horse-9!", "short"), CancellationToken.None);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Single().ErrorMessage.Should().Contain("10 characters");
    }

    [Fact]
    public async Task GetMe_without_a_user_or_for_a_deactivated_user_is_a_401()
    {
        var anonymous = new GetMeQueryHandler(new FakeCurrentUser(null), _users, new FakePermissionChecker());
        await FluentActions.Awaiting(() => anonymous.Handle(new GetMeQuery(), CancellationToken.None)).Should().ThrowAsync<UnauthorizedException>();

        _users.Inactive.Add(_ali.Id);
        var deactivated = new GetMeQueryHandler(new FakeCurrentUser(_ali.Id), _users, new FakePermissionChecker());
        await FluentActions.Awaiting(() => deactivated.Handle(new GetMeQuery(), CancellationToken.None)).Should().ThrowAsync<UnauthorizedException>();
    }
}