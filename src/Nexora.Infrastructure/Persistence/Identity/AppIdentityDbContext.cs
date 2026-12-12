using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;
using Nexora.Infrastructure.Identity;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Identity;

/// <summary>
/// Named AppIdentityDbContext (not "IdentityDbContext") so it never collides with ASP.NET Core Identity's own
/// IdentityDbContext base class. It derives from IdentityUserContext: Identity manages only users and credentials;
/// roles, permissions and scopes are Nexora's own tables (Schema v2 uses int role ids, which Identity's stores cannot mix with Guid user ids).
/// </summary>
public sealed class AppIdentityDbContext(DbContextOptions<AppIdentityDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit, OutboxWriter outbox)
    : IdentityUserContext<ApplicationUser, Guid>(options), IIdentityUnitOfWork
{
    public const string Schema = "identity";

    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserScope> UserScopes => Set<UserScope>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserPermissionException> UserPermissionExceptions => Set<UserPermissionException>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);                       // Identity's own mapping first, ours overrides it
        builder.HasDefaultSchema(Schema);

        // Schema v2 has no claims/logins/tokens tables: we do not use those Identity features.
        builder.Ignore<IdentityUserClaim<Guid>>();
        builder.Ignore<IdentityUserLogin<Guid>>();
        builder.Ignore<IdentityUserToken<Guid>>();

        // The Identity context writes audit rows, so it must MAP the table; PlatformDbContext owns (creates) it.
        AuditLogMapping.Map(builder, ownsTable: false);

        // Week 4: a domain event raised here (none are published yet) would become an outbox row in this same transaction.
        OutboxMessageMapping.Map(builder, ownsTable: false);

        builder.ApplyConfigurationsFromAssembly(
            typeof(AppIdentityDbContext).Assembly,
            t => t.Namespace == typeof(AppIdentityDbContext).Namespace + ".Configurations");
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
        SaveChangesPipeline.RunAsync(this, dispatcher, audit, outbox, () => base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken), cancellationToken);
}

