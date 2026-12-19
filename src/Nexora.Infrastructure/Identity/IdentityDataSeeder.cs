using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;
using Nexora.Infrastructure.Persistence.Identity;

namespace Nexora.Infrastructure.Identity;

/// <summary>Bound from the "Seeding" configuration section. Passwords come from user-secrets or environment variables, never from source.</summary>
public sealed class SeedingOptions
{
    public bool Enabled { get; set; }
    public string? AdminEmail { get; set; }
    public string? AdminPassword { get; set; }
    public bool CreateDemoUsers { get; set; }
    public string? DemoPassword { get; set; }
}

/// <summary>
/// Idempotent: running it twice changes nothing. Permissions and the nine built-in roles are code-owned
/// (Permissions.All and RoleCatalog), so they are re-applied on every run; users are only created when missing.
/// </summary>
internal sealed class IdentityDataSeeder(AppIdentityDbContext db, IUserRepository users, SeedingOptions options, ILogger<IdentityDataSeeder> logger)
{
       private static readonly (string Email, string Name, string Role, string[] Scopes)[] DemoUsers =
    [
        ("ceo@nexora.local",              "Demo CEO",                RoleNames.Ceo,        []),
        ("manager.sales@nexora.local",    "Demo Manager (Sales)",    RoleNames.Manager,    [ScopeCodes.Sales]),
        ("manager.warehouse@nexora.local","Demo Manager (Warehouse)",RoleNames.Manager,    [ScopeCodes.Warehouse]),
        ("manager.purchasing@nexora.local","Demo Manager (Purchasing)",RoleNames.Manager,  [ScopeCodes.Purchasing]),   // Week 4: the only demo user who may approve purchase requests (design A-7)
        ("manager.noscope@nexora.local",  "Demo Manager (no scope)", RoleNames.Manager,    []),
        ("hr@nexora.local",               "Demo HR",                 RoleNames.Hr,         []),
        ("sales@nexora.local",            "Demo Sales",              RoleNames.Sales,      []),
        ("warehouse@nexora.local",        "Demo Warehouse",          RoleNames.Warehouse,  []),
        ("purchasing@nexora.local",       "Demo Purchasing",         RoleNames.Purchasing, []),
        ("finance@nexora.local",          "Demo Finance",            RoleNames.Finance,    []),
        ("employee@nexora.local",         "Demo Employee",           RoleNames.Employee,   [])
    ];


    public async Task SeedAsync(CancellationToken ct)
    {
        await SeedPermissionsAsync(ct);
        await SeedRolesAsync(ct);
        await SeedUsersAsync(ct);
    }

    private async Task SeedPermissionsAsync(CancellationToken ct)
    {
        var existing = await db.Permissions.Select(p => p.Code).ToListAsync(ct);
        var missing = Permissions.All.Except(existing, StringComparer.Ordinal).ToList();

        foreach (var code in missing) db.Permissions.Add(Permission.Create(code));
        if (missing.Count > 0) await db.SaveChangesAsync(ct);
    }

    private async Task SeedRolesAsync(CancellationToken ct)
    {
        var idByCode = await db.Permissions.ToDictionaryAsync(p => p.Code, p => p.Id, ct);
        var roles = await db.Roles.Include(r => r.Permissions).ToListAsync(ct);

        foreach (var (name, codes) in RoleCatalog.Roles)
        {
            var role = roles.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (role is null)
            {
                role = Role.Create(name);
                db.Roles.Add(role);
            }

            role.SetPermissions(codes.Select(code => idByCode[code]).ToList());      // diff: unchanged rows are left alone
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedUsersAsync(CancellationToken ct)
    {
        var roleIds = await db.Roles.ToDictionaryAsync(r => r.Name, r => r.Id, ct);

        if (string.IsNullOrWhiteSpace(options.AdminEmail) || string.IsNullOrWhiteSpace(options.AdminPassword))
            logger.LogWarning("Seeding:AdminEmail / Seeding:AdminPassword are not configured: no administrator was created.");
        else
            await EnsureUserAsync(options.AdminEmail, "System Administrator", options.AdminPassword, roleIds[RoleNames.Admin], [], ct);

        if (!options.CreateDemoUsers) return;

        if (string.IsNullOrWhiteSpace(options.DemoPassword))
        {
            logger.LogWarning("Seeding:CreateDemoUsers is on but Seeding:DemoPassword is empty: demo users were skipped.");
            return;
        }

        foreach (var (email, name, role, scopes) in DemoUsers)
            await EnsureUserAsync(email, name, options.DemoPassword, roleIds[role], scopes, ct);
    }

    private async Task EnsureUserAsync(string email, string fullName, string password, int roleId, string[] scopes, CancellationToken ct)
    {
        var normalized = email.Trim().ToLowerInvariant();
        if (await users.EmailExistsAsync(normalized, ct)) return;

        var result = await users.CreateAsync(new NewUser(normalized, fullName, password, [roleId], scopes), ct);
        if (result.Succeeded) logger.LogInformation("Seeded user {Email}", normalized);
        else logger.LogError("Could not seed {Email}: {Errors}", normalized, string.Join("; ", result.Errors.Select(e => e.Message)));   // typically the password policy
    }
}