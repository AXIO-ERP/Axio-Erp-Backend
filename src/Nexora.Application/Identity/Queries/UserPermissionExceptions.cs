using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Identity.Abstractions;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Identity.Queries;

[RequiresPermission(P.Identity.UserPermissionExceptionView)]
public sealed record GetUserPermissionExceptionsQuery(Guid UserId) : IQuery<IReadOnlyList<UserPermissionExceptionDto>>;

public sealed class GetUserPermissionExceptionsQueryHandler(IUserRepository users, IIdentityQueries queries)
    : IRequestHandler<GetUserPermissionExceptionsQuery, IReadOnlyList<UserPermissionExceptionDto>>
{
    public async Task<IReadOnlyList<UserPermissionExceptionDto>> Handle(GetUserPermissionExceptionsQuery query, CancellationToken ct)
    {
        if (await users.GetActiveAccountAsync(query.UserId, ct) is null)
            throw new NotFoundException("User", query.UserId);

        return await queries.ListUserPermissionExceptionsAsync(query.UserId, ct);
    }
}

[RequiresPermission(P.Identity.UserRead)]
public sealed record GetUserEffectivePermissionsQuery(Guid UserId) : IQuery<UserEffectivePermissionsDto>;

public sealed class GetUserEffectivePermissionsQueryHandler(IUserRepository users, IPermissionChecker permissions)
    : IRequestHandler<GetUserEffectivePermissionsQuery, UserEffectivePermissionsDto>
{
    public async Task<UserEffectivePermissionsDto> Handle(GetUserEffectivePermissionsQuery query, CancellationToken ct)
    {
        if (await users.GetActiveAccountAsync(query.UserId, ct) is null)
            throw new NotFoundException("User", query.UserId);

        var resolved = await permissions.GetEffectivePermissionsAsync(query.UserId, ct);

        return new UserEffectivePermissionsDto(
            query.UserId,
            Order(resolved.Managed),
            Order(resolved.ActiveGrants),
            Order(resolved.ActiveDenies),
            Order(resolved.Effective));
    }

    private static IReadOnlyList<string> Order(IEnumerable<string> codes) =>
        codes.Order(StringComparer.Ordinal).ToList();
}