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
/// Effective set = (role permissions ∪ active Grants) − active Denies.
/// </summary>
internal sealed class PermissionChecker(AppIdentityDbContext db, ICacheService cache, AuthSettings settings, TimeProvider clock) : IPermissionChecker
{
    public static string Key(Guid userId) => $"user:{userId}:permissions";      // design 16.1

    public async Task<IReadOnlySet<string>> GetPermissionsAsync(Guid userId, CancellationToken ct)
    {
        var cached = await cache.GetAsync<string[]>(Key(userId), ct);
        if (cached is not null) return cached.ToHashSet(StringComparer.Ordinal);

        var (resolved, ttl) = await ResolveFromDatabaseAsync(userId, ct);
        await cache.SetAsync(Key(userId), resolved.Effective.ToArray(), ttl, ct);
        return resolved.Effective;
    }

    /// <summary>Fresh breakdown for the effective-permissions endpoint; never served from the effective-set cache.</summary>
    public async Task<EffectivePermissionSet> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct) =>
        (await ResolveFromDatabaseAsync(userId, ct)).Resolved;

    public async Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken ct) =>
        (await GetPermissionsAsync(userId, ct)).Contains(permission);

    public Task InvalidateUserAsync(Guid userId, CancellationToken ct) => cache.RemoveAsync(Key(userId), ct);

    public async Task InvalidateRoleAsync(int roleId, CancellationToken ct)
    {
        var userIds = await db.UserRoles.AsNoTracking().Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).ToListAsync(ct);
        foreach (var userId in userIds)
            await cache.RemoveAsync(Key(userId), ct);
    }

    private async Task<(EffectivePermissionSet Resolved, TimeSpan Ttl)> ResolveFromDatabaseAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // A deactivated (or soft-deleted: the global query filter) user has no permissions at all.
        var isActive = await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive, ct);
        if (!isActive)
            return (EffectivePermissions.Resolve(
                Array.Empty<(string RoleName, IReadOnlyCollection<string> Codes)>(),
                Array.Empty<string>(),
                Array.Empty<PermissionOverride>(),
                now), settings.PermissionCacheTtl);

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

        var exceptionRows = await (from e in db.UserPermissionExceptions.AsNoTracking()
                                   where e.UserId == userId
                                   join p in db.Permissions.AsNoTracking() on e.PermissionId equals p.Id
                                   select new { p.Code, e.Effect, e.ExpiresAtUtc }).ToListAsync(ct);

        var roles = roleRows.Select(r => (r.Name,
            (IReadOnlyCollection<string>)grants.Where(g => g.RoleId == r.Id).Select(g => g.Code).ToList()));

        var overrides = exceptionRows.Select(e => new PermissionOverride(e.Code, e.Effect, e.ExpiresAtUtc));
        var resolved = EffectivePermissions.Resolve(roles, scopes, overrides, now);

        return (resolved, CacheTtl(exceptionRows.Select(e => e.ExpiresAtUtc), now));
    }

    /// <summary>
    /// The cache may not outlive an active exception's expiry, or an expired Deny/Grant would linger in Redis.
    /// With no future expiry the normal 15-minute TTL applies.
    /// </summary>
    private TimeSpan CacheTtl(IEnumerable<DateTime?> exceptionExpiries, DateTime nowUtc)
    {
        var ttl = settings.PermissionCacheTtl;

        var earliest = exceptionExpiries
            .Where(expiry => expiry is { } value && value > nowUtc)
            .Select(expiry => expiry!.Value)
            .DefaultIfEmpty(DateTime.MaxValue)
            .Min();

        if (earliest != DateTime.MaxValue && earliest - nowUtc < ttl)
            ttl = earliest - nowUtc;

        return ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(1);
    }
}