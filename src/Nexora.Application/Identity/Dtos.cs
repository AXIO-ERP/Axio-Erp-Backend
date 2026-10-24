using Nexora.Application.Identity.Abstractions;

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