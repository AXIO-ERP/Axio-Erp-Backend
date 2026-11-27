using FluentValidation;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Identity.Abstractions;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Identity.Queries;

[RequiresPermission(P.Identity.UserRead)]
public sealed record ListUsersQuery(PageQuery Page, bool? IsActive) : IQuery<PagedList<UserDto>>;

public sealed class ListUsersQueryValidator : AbstractValidator<ListUsersQuery>
{
    public ListUsersQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => s is null or "name" or "-name" or "email" or "-email")
            .WithMessage("Sort must be one of: name, -name, email, -email.");     // whitelist, as in Week 1
    }
}

public sealed class ListUsersQueryHandler(IIdentityQueries queries) : IRequestHandler<ListUsersQuery, PagedList<UserDto>>
{
    public Task<PagedList<UserDto>> Handle(ListUsersQuery query, CancellationToken ct) => queries.ListUsersAsync(query.Page, query.IsActive, ct);
}

[RequiresPermission(P.Identity.UserRead)]
public sealed record GetUserQuery(Guid Id) : IQuery<UserDto>;

public sealed class GetUserQueryHandler(IIdentityQueries queries) : IRequestHandler<GetUserQuery, UserDto>
{
    public async Task<UserDto> Handle(GetUserQuery query, CancellationToken ct) =>
        await queries.GetUserAsync(query.Id, ct) ?? throw new NotFoundException("User", query.Id);
}

[RequiresPermission(P.Identity.RoleRead)]
public sealed record ListRolesQuery : IQuery<IReadOnlyList<RoleDto>>;

public sealed class ListRolesQueryHandler(IIdentityQueries queries) : IRequestHandler<ListRolesQuery, IReadOnlyList<RoleDto>>
{
    public Task<IReadOnlyList<RoleDto>> Handle(ListRolesQuery query, CancellationToken ct) => queries.ListRolesAsync(ct);
}

[RequiresPermission(P.Identity.RoleRead)]
public sealed record GetRoleQuery(int Id) : IQuery<RoleDto>;

public sealed class GetRoleQueryHandler(IIdentityQueries queries) : IRequestHandler<GetRoleQuery, RoleDto>
{
    public async Task<RoleDto> Handle(GetRoleQuery query, CancellationToken ct) =>
        await queries.GetRoleAsync(query.Id, ct) ?? throw new NotFoundException("Role", query.Id);
}

[RequiresPermission(P.Identity.PermissionRead)]
public sealed record ListPermissionsQuery : IQuery<IReadOnlyList<PermissionDto>>;

public sealed class ListPermissionsQueryHandler(IIdentityQueries queries) : IRequestHandler<ListPermissionsQuery, IReadOnlyList<PermissionDto>>
{
    public Task<IReadOnlyList<PermissionDto>> Handle(ListPermissionsQuery query, CancellationToken ct) => queries.ListPermissionsAsync(ct);
}