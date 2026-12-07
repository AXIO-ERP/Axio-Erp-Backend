using FluentAssertions;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Models;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;
using Nexora.Application.Identity.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;

namespace Nexora.Application.UnitTests.Identity;

public class UserAdministrationTests
{
    private static readonly DateTime Now = new(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Now);
    private readonly FakeUsers _users = new();
    private readonly InMemoryRefreshTokens _store = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserAccount _ali;

    public UserAdministrationTests()
    {
        _ali = _users.Add("ali@nexora.test", "Correct-Horse-9!", RoleNames.Sales);
        new AuditScope().Begin("Test.Action");                    // normally opened by the AuditBehavior
    }

    [Fact]
    public async Task An_admin_cannot_deactivate_themselves()
    {
        var sut = new SetUserActiveCommandHandler(new FakeCurrentUser(_ali.Id), _users, _store, new FakePermissionChecker(), _uow, new FakeIdentityQueries(), _clock);

        var act = () => sut.Handle(new SetUserActiveCommand(_ali.Id, false), CancellationToken.None);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("CANNOT_DEACTIVATE_SELF");
        _users.Inactive.Should().BeEmpty();
    }

    [Fact]
    public async Task Deactivating_a_user_revokes_their_sessions_and_clears_their_cached_permissions()
    {
        var admin = Guid.NewGuid();
        var token = RefreshToken.Issue(_ali.Id, "hash-raw-A", Now, TimeSpan.FromDays(7), null);
        _store.Add(token);
        var permissions = new FakePermissionChecker();
        var sut = new SetUserActiveCommandHandler(new FakeCurrentUser(admin), _users, _store, permissions, _uow, new FakeIdentityQueries(), _clock);

        await sut.Handle(new SetUserActiveCommand(_ali.Id, false), CancellationToken.None);

        token.RevokedAtUtc.Should().NotBeNull();
        permissions.InvalidatedUsers.Should().Equal(_ali.Id);
        _uow.SaveCount.Should().Be(1, "deactivation and session revocation share one commit");
    }
}

/// <summary>Read side stub: the admin handlers only call GetUserAsync after committing, to build their response.</summary>
internal sealed class FakeIdentityQueries : IIdentityQueries
{
    public Task<PagedList<UserDto>> ListUsersAsync(PageQuery page, bool? isActive, CancellationToken ct) => throw new NotImplementedException();
    public Task<UserDto?> GetUserAsync(Guid id, CancellationToken ct) => Task.FromResult<UserDto?>(new(id, "x@nexora.test", "X", true, [], [], DateTime.UtcNow));
    public Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct) => throw new NotImplementedException();
    public Task<RoleDto?> GetRoleAsync(int id, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<PermissionDto>> ListPermissionsAsync(CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<UserPermissionExceptionDto>> ListUserPermissionExceptionsAsync(Guid userId, CancellationToken ct) => throw new NotImplementedException();
}