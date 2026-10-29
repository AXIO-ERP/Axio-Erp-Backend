using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;
using Nexora.Infrastructure.Persistence.Identity;

namespace Nexora.Infrastructure.Identity;

/// <summary>
/// The domain service of design 4.3: "what may this user really do?". Cache-aside (design 16.2):
/// read Redis, on a miss compute from SQL Server and store with a TTL. Redis is never the source of truth,
/// and a Redis outage only costs speed (ICacheService degrades to "miss").
/// </summary>
internal sealed class PermissionChecker(AppIdentityDbContext db, ICacheService cache, AuthSettings settings) : IPermissionChecker
{
    public static string Key(Guid userId) => $"user:{userId}:permissions";      // design 16.1

    public async Task<IReadOnlySet<string>> GetPermissionsAsync(Guid userId, CancellationToken ct)
    {
        var cached = await cache.GetAsync<string[]>(Key(userId), ct);
        if (cached is not null) return cached.ToHashSet(StringComparer.Ordinal);

        var resolved = await ResolveFromDatabaseAsync(userId, ct);
        await cache.SetAsync(Key(userId), resolved.ToArray(), settings.PermissionCacheTtl, ct);
        return resolved;
    }

    public async Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken ct) =>
        (await GetPermissionsAsync(userId, ct)).Contains(permission);

    public Task InvalidateUserAsync(Guid userId, CancellationToken ct) => cache.RemoveAsync(Key(userId), ct);

    public async Task InvalidateRoleAsync(int roleId, CancellationToken ct)
    {
        var userIds = await db.UserRoles.AsNoTracking().Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).ToListAsync(ct);
        foreach (var userId in userIds)
            await cache.RemoveAsync(Key(userId), ct);
    }

    private async Task<HashSet<string>> ResolveFromDatabaseAsync(Guid userId, CancellationToken ct)
    {
        // A deactivated (or soft-deleted: the global query filter) user has no permissions at all.
        var isActive = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive, ct);
        if (!isActive) return [];

        var roleRows = await (from ur in db.UserRoles.AsNoTracking()
                              where ur.UserId == userId
                              join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                              select new { r.Id, r.Name }).ToListAsync(ct);

        var scopes = await db.UserScopes.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.ScopeCode).ToListAsync(ct);

        var roleIds = roleRows.Select(r => r.Id).ToList();
        var grants = await (from rp in db.RolePermissions.AsNoTracking()
                            where roleIds.Contains(rp.RoleId)
                            join p in db.Permissions.AsNoTracking() on rp.PermissionId equals p.Id
                            select new { rp.RoleId, p.Code }).ToListAsync(ct);

        var roles = roleRows.Select(r => (r.Name,
            (IReadOnlyCollection<string>)grants.Where(g => g.RoleId == r.Id).Select(g => g.Code).ToList()));

        return EffectivePermissions.Resolve(roles, scopes);          // pure, unit-tested: Manager + DepartmentScope gating
    }
}
