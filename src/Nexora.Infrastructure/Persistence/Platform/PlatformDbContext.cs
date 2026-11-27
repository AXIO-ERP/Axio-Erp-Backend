using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Interfaces;
using Nexora.Infrastructure.Persistence.Common;

namespace Nexora.Infrastructure.Persistence.Platform;

/// <summary>Cross-cutting tables (design 6.1 "Platform"). Today: audit.AuditLogs. Weeks 4 and 6 add outbox and notifications.</summary>
public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit)
    : ModuleDbContext(options, dispatcher, audit)
{
    public const string Schema = "audit";

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        AuditLogMapping.Map(modelBuilder, ownsTable: true);

        // Schema v2: audit.AuditLogs.UserId > identity.Users.Id. The Users table belongs to the Identity context,
        // so here it is only a stub that migrations skip. The FK constraint itself IS created, which is why
        // the Identity migration must be applied first.
        modelBuilder.Entity<UserRef>(b =>
        {
            b.ToTable("Users", "identity", t => t.ExcludeFromMigrations());
            b.HasKey(u => u.Id);
            b.Property(u => u.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<AuditLog>()
            .HasOne<UserRef>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}

