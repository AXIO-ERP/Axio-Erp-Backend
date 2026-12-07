using Microsoft.EntityFrameworkCore;

using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;

namespace Nexora.Infrastructure.Persistence.Identity.Repositories;

internal sealed class RoleRepository(AppIdentityDbContext db) : IRoleRepository
{
    public Task<Role?> GetByIdAsync(int id, CancellationToken ct) =>
        db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<bool> NameExistsAsync(string name, CancellationToken ct) =>
        db.Roles.AnyAsync(r => r.Name == name, ct);                  // SQL Server's default collation is case-insensitive

    public async Task<IReadOnlyList<int>> GetExistingIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct) =>
        await db.Roles.Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);

    public Task<bool> HasUsersAsync(int roleId, CancellationToken ct) =>
        db.UserRoles.AnyAsync(ur => ur.RoleId == roleId, ct);

    public void Add(Role role) => db.Roles.Add(role);
    public void Remove(Role role) => db.Roles.Remove(role);
}

internal sealed class PermissionRepository(AppIdentityDbContext db) : IPermissionRepository
{
    public Task<Permission?> GetByIdAsync(int id, CancellationToken ct) =>
        db.Permissions.FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<IReadOnlyDictionary<string, int>> GetIdsByCodesAsync(IReadOnlyCollection<string> codes, CancellationToken ct) =>
        await db.Permissions.Where(p => codes.Contains(p.Code)).ToDictionaryAsync(p => p.Code, p => p.Id, ct);

    public Task<bool> CodeExistsAsync(string code, CancellationToken ct) =>
        db.Permissions.AnyAsync(p => p.Code == code, ct);

    public void Add(Permission permission) => db.Permissions.Add(permission);
}

internal sealed class UserPermissionExceptionRepository(AppIdentityDbContext db) : IUserPermissionExceptionRepository
{
    public Task<UserPermissionException?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.UserPermissionExceptions.FirstOrDefaultAsync(e => e.Id == id, ct);

    public Task<UserPermissionException?> GetForUserAsync(Guid userId, int permissionId, CancellationToken ct) =>
        db.UserPermissionExceptions.FirstOrDefaultAsync(e => e.UserId == userId && e.PermissionId == permissionId, ct);

    public void Add(UserPermissionException exception) => db.UserPermissionExceptions.Add(exception);

    public void Remove(UserPermissionException exception) => db.UserPermissionExceptions.Remove(exception);
}

internal sealed class RefreshTokenRepository(AppIdentityDbContext db) : IRefreshTokenRepository
{
    public Task<RefreshToken?> GetByHashAsync(string tokenHash, CancellationToken ct) =>
        db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

    public async Task<IReadOnlyList<RefreshToken>> GetChainCandidatesAsync(Guid userId, DateTime since, CancellationToken ct) =>
        await db.RefreshTokens.Where(t => t.UserId == userId && t.CreatedAtUtc >= since).ToListAsync(ct);

    public async Task<IReadOnlyList<RefreshToken>> GetActiveForUserAsync(Guid userId, DateTime nowUtc, CancellationToken ct) =>
        await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAtUtc == null && t.ExpiresAtUtc > nowUtc).ToListAsync(ct);

    public void Add(RefreshToken token) => db.RefreshTokens.Add(token);
}