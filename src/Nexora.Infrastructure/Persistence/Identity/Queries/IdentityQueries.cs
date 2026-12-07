using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Models;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;
using Nexora.Infrastructure.Identity;
namespace Nexora.Infrastructure.Persistence.Identity.Queries;

internal sealed class IdentityQueries(AppIdentityDbContext db) : IIdentityQueries
{
    public async Task<PagedList<UserDto>> ListUsersAsync(PageQuery page, bool? isActive, CancellationToken ct)
    {
        var query = db.Users.AsNoTracking().AsQueryable();

        if (isActive is not null) query = query.Where(u => u.IsActive == isActive.Value);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(u => u.Email!.Contains(term) || u.FullName.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var descending = page.Sort?.StartsWith('-') == true;
        IOrderedQueryable<ApplicationUser> ordered = page.Sort?.TrimStart('-').ToLowerInvariant() switch
        {
            "email" => descending ? query.OrderByDescending(u => u.Email) : query.OrderBy(u => u.Email),
            _ => descending ? query.OrderByDescending(u => u.FullName) : query.OrderBy(u => u.FullName)
        };

        var rows = await ordered.ThenBy(u => u.Id).Skip(page.Skip).Take(page.SafePageSize)
            .Select(u => new { u.Id, u.Email, u.FullName, u.IsActive, u.CreatedAtUtc }).ToListAsync(ct);

        var ids = rows.Select(r => r.Id).ToList();
        var roles = await RolesOfAsync(ids, ct);
        var scopes = await ScopesOfAsync(ids, ct);

        var items = rows.Select(r => new UserDto(r.Id, r.Email!, r.FullName, r.IsActive,
            roles.GetValueOrDefault(r.Id) ?? [], scopes.GetValueOrDefault(r.Id) ?? [], r.CreatedAtUtc)).ToList();
        return new PagedList<UserDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<UserDto?> GetUserAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new { u.Id, u.Email, u.FullName, u.IsActive, u.CreatedAtUtc }).FirstOrDefaultAsync(ct);
        if (row is null) return null;

        var roles = await RolesOfAsync([id], ct);
        var scopes = await ScopesOfAsync([id], ct);
        return new UserDto(row.Id, row.Email!, row.FullName, row.IsActive,
            roles.GetValueOrDefault(id) ?? [], scopes.GetValueOrDefault(id) ?? [], row.CreatedAtUtc);
    }

    public async Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct);
        var grants = await GrantsAsync(roles.Select(r => r.Id).ToList(), ct);
        return roles.Select(r => ToDto(r.Id, r.Name, grants)).ToList();
    }

    public async Task<RoleDto?> GetRoleAsync(int id, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Id, r.Name }).FirstOrDefaultAsync(ct);
        if (role is null) return null;
        return ToDto(role.Id, role.Name, await GrantsAsync([id], ct));
    }

    public async Task<IReadOnlyList<PermissionDto>> ListPermissionsAsync(CancellationToken ct) =>
        await db.Permissions.AsNoTracking().OrderBy(p => p.Code).Select(p => new PermissionDto(p.Id, p.Code)).ToListAsync(ct);

    public async Task<IReadOnlyList<UserPermissionExceptionDto>> ListUserPermissionExceptionsAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (from e in db.UserPermissionExceptions.AsNoTracking()
                          where e.UserId == userId
                          join p in db.Permissions.AsNoTracking() on e.PermissionId equals p.Id
                          orderby p.Code
                          select new
                          {
                              e.Id,
                              e.UserId,
                              e.PermissionId,
                              p.Code,
                              e.Effect,
                              e.Reason,
                              e.ExpiresAtUtc,
                              e.CreatedAtUtc,
                              e.CreatedByUserId,
                              e.ModifiedAtUtc,
                              e.ModifiedByUserId
                          }).ToListAsync(ct);

        return rows.Select(r => new UserPermissionExceptionDto(r.Id, r.UserId, r.PermissionId, r.Code,
            PermissionEffects.Name(r.Effect), r.Reason, r.ExpiresAtUtc, r.CreatedAtUtc, r.CreatedByUserId,
            r.ModifiedAtUtc, r.ModifiedByUserId)).ToList();
    }

    private static RoleDto ToDto(int id, string name, ILookup<int, string> grants) =>
        new(id, name, RoleNames.BuiltIn.Contains(name, StringComparer.OrdinalIgnoreCase), grants[id].Order(StringComparer.Ordinal).ToList());

    private async Task<ILookup<int, string>> GrantsAsync(List<int> roleIds, CancellationToken ct)
    {
        var rows = await (from rp in db.RolePermissions.AsNoTracking()
                          where roleIds.Contains(rp.RoleId)
                          join p in db.Permissions.AsNoTracking() on rp.PermissionId equals p.Id
                          select new { rp.RoleId, p.Code }).ToListAsync(ct);
        return rows.ToLookup(r => r.RoleId, r => r.Code);
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> RolesOfAsync(List<Guid> userIds, CancellationToken ct)
    {
        var rows = await (from ur in db.UserRoles.AsNoTracking()
                          where userIds.Contains(ur.UserId)
                          join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                          select new { ur.UserId, r.Name }).ToListAsync(ct);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Name).Order(StringComparer.Ordinal).ToList());
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> ScopesOfAsync(List<Guid> userIds, CancellationToken ct)
    {
        var rows = await db.UserScopes.AsNoTracking().Where(s => userIds.Contains(s.UserId)).Select(s => new { s.UserId, s.ScopeCode }).ToListAsync(ct);
        return rows.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.ScopeCode).Order(StringComparer.Ordinal).ToList());
    }
}