using Nexora.Application.Identity;

namespace Nexora.Api.Contracts.Identity;

public sealed record LoginRequest(string Email, string Password);

/// <summary>The refresh token is NOT in this body: it travels only in the httpOnly cookie.</summary>
public sealed record LoginResponse(string AccessToken, DateTime AccessTokenExpiresAtUtc, ProfileDto User)
{
    public static LoginResponse From(AuthResult r) => new(r.AccessToken, r.AccessTokenExpiresAtUtc, r.Profile);
}

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record CreateUserRequest(string Email, string FullName, string Password, IReadOnlyList<int>? RoleIds, IReadOnlyList<string>? Scopes);
public sealed record UpdateUserRequest(string FullName);
public sealed record SetUserRolesRequest(IReadOnlyList<int>? RoleIds);
public sealed record SetUserScopesRequest(IReadOnlyList<string>? Scopes);

public sealed record CreateRoleRequest(string Name, IReadOnlyList<string>? PermissionCodes);
public sealed record SetRolePermissionsRequest(IReadOnlyList<string>? PermissionCodes);

public sealed record CreatePermissionRequest(string Code);

public sealed record CreateUserPermissionExceptionRequest(
    int PermissionId, string Effect, string Reason, DateTime? ExpiresAtUtc);

public sealed record UpdateUserPermissionExceptionRequest(
    string Effect, string Reason, DateTime? ExpiresAtUtc);