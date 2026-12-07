using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;

namespace Nexora.Application.Identity;

public sealed record ProfileDto(
    Guid Id, string Email, string FullName,
    IReadOnlyList<string> Roles, IReadOnlyList<string> Scopes, IReadOnlyList<string> Permissions)
{
    public static ProfileDto From(UserAccount account, IEnumerable<string> permissions) =>
        new(account.Id, account.Email, account.FullName, account.Roles, account.Scopes,
            permissions.Order(StringComparer.Ordinal).ToList());
}

/// <summary>Handler result. The raw refresh token is for the cookie only: the API never puts it in a JSON body.</summary>
public sealed record AuthResult(
    string AccessToken, DateTime AccessTokenExpiresAtUtc,
    string RefreshToken, DateTime RefreshTokenExpiresAtUtc,
    ProfileDto Profile);

public sealed record UserDto(
    Guid Id, string Email, string FullName, bool IsActive,
    IReadOnlyList<string> Roles, IReadOnlyList<string> Scopes, DateTime CreatedAtUtc);

public sealed record RoleDto(int Id, string Name, bool IsBuiltIn, IReadOnlyList<string> Permissions);

public sealed record PermissionDto(int Id, string Code);

public sealed record UserPermissionExceptionDto(
    Guid Id, Guid UserId, int PermissionId, string PermissionCode, string Effect, string Reason,
    DateTime? ExpiresAtUtc, DateTime CreatedAtUtc, Guid CreatedByUserId, DateTime? ModifiedAtUtc, Guid? ModifiedByUserId)
{
    public static UserPermissionExceptionDto From(UserPermissionException exception, string permissionCode) =>
        new(exception.Id, exception.UserId, exception.PermissionId, permissionCode, PermissionEffects.Name(exception.Effect),
            exception.Reason, exception.ExpiresAtUtc, exception.CreatedAtUtc, exception.CreatedByUserId,
            exception.ModifiedAtUtc, exception.ModifiedByUserId);
}

public sealed record UserEffectivePermissionsDto(
    Guid UserId,
    IReadOnlyList<string> ManagedPermissions,
    IReadOnlyList<string> ActiveGrants,
    IReadOnlyList<string> ActiveDenies,
    IReadOnlyList<string> EffectivePermissions);