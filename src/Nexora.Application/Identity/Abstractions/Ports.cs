using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Models;
using Nexora.Domain.Identity;

namespace Nexora.Application.Identity.Abstractions;

public interface IIdentityUnitOfWork : IUnitOfWork { }

public enum CredentialStatus { Success, InvalidCredentials, LockedOut, Inactive }

public sealed record UserAccount(Guid Id, string Email, string FullName, IReadOnlyList<string> Roles, IReadOnlyList<string> Scopes);

public sealed record CredentialCheckResult(CredentialStatus Status, UserAccount? Account);

public sealed record NewUser(string Email, string FullName, string Password, IReadOnlyCollection<int> RoleIds, IReadOnlyCollection<string> Scopes);

/// <summary>One failure reported by ASP.NET Core Identity, mapped to the request field it belongs to ("Password", "Email" or "" for general).</summary>
public sealed record FieldError(string Field, string Message);

public sealed record CreateUserResult(bool Succeeded, Guid? UserId, IReadOnlyList<FieldError> Errors);

public enum PasswordChangeStatus { Succeeded, WrongCurrentPassword, Rejected }

public sealed record PasswordChangeResult(PasswordChangeStatus Status, IReadOnlyList<FieldError> Errors);

/// <summary>
/// Thin wrapper over ASP.NET Core Identity's UserManager (design 4.3).
/// CreateAsync and ChangePasswordAsync go through UserManager, which SAVES by itself.
/// The Set* and UpdateProfile methods only change tracked state and return false when the user does not exist; the handler commits.
/// </summary>
public interface IUserRepository
{
    Task<CredentialCheckResult> CheckCredentialsAsync(string email, string password, CancellationToken ct);
    Task<UserAccount?> GetActiveAccountAsync(Guid userId, CancellationToken ct);
    Task<bool> EmailExistsAsync(string email, CancellationToken ct);
    Task<CreateUserResult> CreateAsync(NewUser user, CancellationToken ct);
    Task<PasswordChangeResult> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, CancellationToken ct);
    Task<bool> SetRolesAsync(Guid userId, IReadOnlyCollection<int> roleIds, CancellationToken ct);
    Task<bool> SetScopesAsync(Guid userId, IReadOnlyCollection<string> scopes, CancellationToken ct);
    Task<bool> SetActiveAsync(Guid userId, bool isActive, CancellationToken ct);
    Task<bool> UpdateProfileAsync(Guid userId, string fullName, CancellationToken ct);
}

public interface IRoleRepository
{
    Task<Role?> GetByIdAsync(int id, CancellationToken ct);
    Task<bool> NameExistsAsync(string name, CancellationToken ct);
    Task<IReadOnlyList<int>> GetExistingIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct);
    Task<bool> HasUsersAsync(int roleId, CancellationToken ct);
    void Add(Role role);
    void Remove(Role role);
}

/// <summary>Read side of the Identity module: projects straight to DTOs, no tracking.</summary>
public interface IIdentityQueries
{
    Task<PagedList<UserDto>> ListUsersAsync(PageQuery page, bool? isActive, CancellationToken ct);
    Task<UserDto?> GetUserAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct);
    Task<RoleDto?> GetRoleAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<PermissionDto>> ListPermissionsAsync(CancellationToken ct);
    Task<IReadOnlyList<UserPermissionExceptionDto>> ListUserPermissionExceptionsAsync(Guid userId, CancellationToken ct);
}

public interface IPermissionRepository
{
    Task<Permission?> GetByIdAsync(int id, CancellationToken ct);
    Task<IReadOnlyDictionary<string, int>> GetIdsByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken ct);
    Task<bool> CodeExistsAsync(string code, CancellationToken ct);
    void Add(Permission permission);
}

public interface IUserPermissionExceptionRepository
{
    Task<UserPermissionException?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<UserPermissionException?> GetForUserAsync(Guid userId, int permissionId, CancellationToken ct);
    void Add(UserPermissionException exception);
    void Remove(UserPermissionException exception);
}

public interface IRefreshTokenRepository
{
    Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct);
    /// <summary>Tokens of one user created at/after <paramref name="since"/>: the candidates for a rotation chain.</summary>
    Task<IReadOnlyList<RefreshToken>> GetChainCandidatesAsync(Guid userId, DateTime since, CancellationToken ct);
    Task<IReadOnlyList<RefreshToken>> GetActiveForUserAsync(Guid userId, DateTime nowUtc, CancellationToken ct);
    void Add(RefreshToken token);
}

public sealed record AccessTokenResult(string Token, DateTime ExpiresAtUtc);

public sealed record AccessTokenRequest(UserAccount User, Guid? EmployeeId);

public sealed record RefreshSecret(string Raw, string Hash);

public interface ITokenService
{
    AccessTokenResult CreateAccessToken(AccessTokenRequest request);
    RefreshSecret NewRefreshSecret();
    string HashRefreshSecret(string raw);
}

/// <summary>HR owns the Employee ↔ User link (Schema v2). Until Week 8 the answer is always null.</summary>
public interface IEmployeeIdResolver
{
    Task<Guid?> ResolveAsync(Guid userId, CancellationToken ct);
}

/// <summary>Domain service from design 4.3. Resolves the user's real permission set (roles + DepartmentScope + exceptions).</summary>
public interface IPermissionChecker
{
    Task<IReadOnlySet<string>> GetPermissionsAsync(Guid userId, CancellationToken ct);
    Task<EffectivePermissionSet> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct);
    Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken ct);
    Task InvalidateUserAsync(Guid userId, CancellationToken ct);
    Task InvalidateRoleAsync(int roleId, CancellationToken ct);
}