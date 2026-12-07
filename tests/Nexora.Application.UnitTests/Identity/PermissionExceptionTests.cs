using FluentAssertions;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;
using Nexora.Application.Identity.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;

namespace Nexora.Application.UnitTests.Identity;

public class PermissionExceptionTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new(Now);
    private readonly FakeUsers _users = new();
    private readonly FakePermissions _permissions = new();
    private readonly InMemoryPermissionExceptions _exceptions = new();
    private readonly FakePermissionChecker _checker = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly Guid _actor = Guid.NewGuid();
    private readonly UserAccount _target;

    public PermissionExceptionTests()
    {
        _target = _users.Add("target@nexora.test", "Correct-Horse-9!", RoleNames.Employee);
    }

    [Fact]
    public async Task Creating_a_grant_saves_commits_and_invalidates_the_target_cache()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        var sut = CreateHandler();

        var dto = await sut.Handle(new CreateUserPermissionExceptionCommand(
            _target.Id, 3, "Grant", "Temporary reporting", null), CancellationToken.None);

        dto.Effect.Should().Be("Grant");
        dto.PermissionCode.Should().Be(Permissions.Inventory.WarehouseRead);
        dto.CreatedByUserId.Should().Be(_actor);
        _exceptions.Items.Should().ContainSingle();
        _uow.SaveCount.Should().Be(1);
        _checker.InvalidatedUsers.Should().Equal(_target.Id);
    }

    [Fact]
    public async Task A_duplicate_user_permission_pair_is_a_conflict()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        _exceptions.Add(UserPermissionException.Create(_target.Id, 3, PermissionEffect.Grant, "Existing", null, _actor, Now));
        var sut = CreateHandler();

        var act = () => sut.Handle(new CreateUserPermissionExceptionCommand(
            _target.Id, 3, "Deny", "Second", null), CancellationToken.None);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_EXISTS");
        _uow.SaveCount.Should().Be(0);
        _checker.InvalidatedUsers.Should().BeEmpty();
    }

    [Fact]
    public async Task An_actor_cannot_manage_their_own_exceptions()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        var self = _users.Add("self@nexora.test", "Correct-Horse-9!", RoleNames.Employee);
        var sut = new CreateUserPermissionExceptionCommandHandler(
            new FakeCurrentUser(self.Id), _users, _permissions, _exceptions, _checker, _uow, _clock);

        var act = () => sut.Handle(new CreateUserPermissionExceptionCommand(
            self.Id, 3, "Grant", "Self", null), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        _uow.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task A_security_administration_permission_cannot_be_granted()
    {
        _permissions.With(9, Permissions.Identity.UserPermissionExceptionManage);
        var sut = CreateHandler();

        var act = () => sut.Handle(new CreateUserPermissionExceptionCommand(
            _target.Id, 9, "Grant", "Circular escalation", null), CancellationToken.None);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_PROTECTED");
        _uow.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task A_security_administration_permission_may_still_be_denied()
    {
        _permissions.With(9, Permissions.Identity.UserPermissionExceptionManage);
        var sut = CreateHandler();

        var dto = await sut.Handle(new CreateUserPermissionExceptionCommand(
            _target.Id, 9, "Deny", "No exception management", null), CancellationToken.None);

        dto.Effect.Should().Be("Deny");
        _uow.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task An_expiry_in_the_past_is_rejected()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        var sut = CreateHandler();

        var act = () => sut.Handle(new CreateUserPermissionExceptionCommand(
            _target.Id, 3, "Grant", "Expired already", Now.AddMinutes(-1)), CancellationToken.None);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_EXPIRY_INVALID");
        _uow.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_target_user_is_not_found()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        var sut = CreateHandler();

        var act = () => sut.Handle(new CreateUserPermissionExceptionCommand(
            Guid.NewGuid(), 3, "Grant", "Ghost", null), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task An_unknown_permission_is_not_found()
    {
        var sut = CreateHandler();

        var act = () => sut.Handle(new CreateUserPermissionExceptionCommand(
            _target.Id, 404, "Grant", "Ghost permission", null), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Updating_an_exception_of_another_user_is_not_found()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        var other = _users.Add("other@nexora.test", "Correct-Horse-9!", RoleNames.Employee);
        var entity = UserPermissionException.Create(other.Id, 3, PermissionEffect.Grant, "Owned by other", null, _actor, Now);
        _exceptions.Add(entity);
        var sut = UpdateHandler();

        var act = () => sut.Handle(new UpdateUserPermissionExceptionCommand(
            _target.Id, entity.Id, "Deny", "Hijack", null), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
        entity.Effect.Should().Be(PermissionEffect.Grant);
    }

    [Fact]
    public async Task Updating_changes_the_exception_and_invalidates_the_cache()
    {
        _permissions.With(3, Permissions.Inventory.WarehouseRead);
        var entity = UserPermissionException.Create(_target.Id, 3, PermissionEffect.Grant, "Initial", null, _actor, Now);
        _exceptions.Add(entity);
        var sut = UpdateHandler();

        var dto = await sut.Handle(new UpdateUserPermissionExceptionCommand(
            _target.Id, entity.Id, "Deny", "Changed", Now.AddDays(3)), CancellationToken.None);

        dto.Effect.Should().Be("Deny");
        dto.Reason.Should().Be("Changed");
        _uow.SaveCount.Should().Be(1);
        _checker.InvalidatedUsers.Should().Equal(_target.Id);
    }

    [Fact]
    public async Task Deleting_an_exception_of_another_user_is_not_found()
    {
        var other = _users.Add("other@nexora.test", "Correct-Horse-9!", RoleNames.Employee);
        var entity = UserPermissionException.Create(other.Id, 3, PermissionEffect.Grant, "Owned by other", null, _actor, Now);
        _exceptions.Add(entity);
        var sut = new DeleteUserPermissionExceptionCommandHandler(new FakeCurrentUser(_actor), _exceptions, _checker, _uow);

        var act = () => sut.Handle(new DeleteUserPermissionExceptionCommand(_target.Id, entity.Id), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
        _exceptions.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Deleting_removes_the_row_and_invalidates_the_cache()
    {
        var entity = UserPermissionException.Create(_target.Id, 3, PermissionEffect.Grant, "Remove me", null, _actor, Now);
        _exceptions.Add(entity);
        var sut = new DeleteUserPermissionExceptionCommandHandler(new FakeCurrentUser(_actor), _exceptions, _checker, _uow);

        await sut.Handle(new DeleteUserPermissionExceptionCommand(_target.Id, entity.Id), CancellationToken.None);

        _exceptions.Items.Should().BeEmpty();
        _uow.SaveCount.Should().Be(1);
        _checker.InvalidatedUsers.Should().Equal(_target.Id);
    }

    private CreateUserPermissionExceptionCommandHandler CreateHandler() =>
        new(new FakeCurrentUser(_actor), _users, _permissions, _exceptions, _checker, _uow, _clock);

    private UpdateUserPermissionExceptionCommandHandler UpdateHandler() =>
        new(new FakeCurrentUser(_actor), _users, _permissions, _exceptions, _checker, _uow, _clock);
}

internal sealed class FakePermissions : IPermissionRepository
{
    private readonly Dictionary<int, Permission> _byId = [];

    public FakePermissions With(int id, string code)
    {
        _byId[id] = Permission.Create(code);
        return this;
    }

    public Task<Permission?> GetByIdAsync(int id, CancellationToken ct) => Task.FromResult(_byId.GetValueOrDefault(id));

    public Task<IReadOnlyDictionary<string, int>> GetIdsByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken ct) =>
        throw new NotImplementedException();

    public Task<bool> CodeExistsAsync(string code, CancellationToken ct) => throw new NotImplementedException();

    public void Add(Permission permission) => throw new NotImplementedException();
}

internal sealed class InMemoryPermissionExceptions : IUserPermissionExceptionRepository
{
    public List<UserPermissionException> Items { get; } = [];

    public Task<UserPermissionException?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(e => e.Id == id));

    public Task<UserPermissionException?> GetForUserAsync(Guid userId, int permissionId, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(e => e.UserId == userId && e.PermissionId == permissionId));

    public void Add(UserPermissionException exception) => Items.Add(exception);

    public void Remove(UserPermissionException exception) => Items.Remove(exception);
}