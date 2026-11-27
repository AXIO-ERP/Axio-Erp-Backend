using FluentAssertions;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Behaviors;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Security;

namespace Nexora.Application.UnitTests.Identity;

public class BehaviorTests
{
    private const string Permission = "inventory.warehouse.create";

    [RequiresPermission(Permission)] private sealed record Secured : IRequest<string>;
    private sealed record Open : IRequest<string>;
    [Auditable("Thing.Changed")] private sealed record Audited : IRequest<string>;

    private static readonly RequestHandlerDelegate<string> Next = () => Task.FromResult("handled");

    private readonly FakePermissionChecker _permissions = new();

    [Fact]
    public async Task A_request_without_the_attribute_is_not_checked_at_all()
    {
        var sut = new AuthorizationBehavior<Open, string>(new FakeCurrentUser(null), _permissions);

        (await sut.Handle(new Open(), Next, CancellationToken.None)).Should().Be("handled");
    }

    [Fact]
    public async Task A_protected_request_without_a_caller_is_a_401()
    {
        var sut = new AuthorizationBehavior<Secured, string>(new FakeCurrentUser(null), _permissions);

        (await FluentActions.Awaiting(() => sut.Handle(new Secured(), Next, CancellationToken.None)).Should().ThrowAsync<UnauthorizedException>())
            .Which.Code.Should().Be("UNAUTHORIZED");
    }

    [Fact]
    public async Task A_protected_request_without_the_permission_is_a_403_and_the_handler_never_runs()
    {
        var ran = false;
        var sut = new AuthorizationBehavior<Secured, string>(new FakeCurrentUser(Guid.NewGuid()), _permissions);

        var act = () => sut.Handle(new Secured(), () => { ran = true; return Next(); }, CancellationToken.None);

        (await act.Should().ThrowAsync<ForbiddenException>()).Which.Message.Should().Contain(Permission);
        ran.Should().BeFalse();
    }

    [Fact]
    public async Task A_protected_request_with_the_permission_runs()
    {
        _permissions.Granted.Add(Permission);
        var sut = new AuthorizationBehavior<Secured, string>(new FakeCurrentUser(Guid.NewGuid()), _permissions);

        (await sut.Handle(new Secured(), Next, CancellationToken.None)).Should().Be("handled");
    }

    [Fact]
    public async Task An_auditable_command_opens_the_audit_scope_with_its_action_name()
    {
        var scope = new AuditScope();

        await new AuditBehavior<Audited, string>(scope).Handle(new Audited(), Next, CancellationToken.None);

        scope.Action.Should().Be("Thing.Changed");
    }

    [Fact]
    public async Task A_command_without_the_attribute_leaves_the_scope_closed()
    {
        var scope = new AuditScope();

        await new AuditBehavior<Open, string>(scope).Handle(new Open(), Next, CancellationToken.None);

        scope.Action.Should().BeNull();
    }

    [Fact]
    public void Recording_without_an_open_scope_and_without_an_action_is_a_programming_error()
    {
        var scope = new AuditScope();

        FluentActions.Invoking(() => scope.Record("User", "1")).Should().Throw<InvalidOperationException>();
    }
}