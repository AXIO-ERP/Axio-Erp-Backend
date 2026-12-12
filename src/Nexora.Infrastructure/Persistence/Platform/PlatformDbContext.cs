using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Interfaces;
using Nexora.Infrastructure.Persistence.Common;

namespace Nexora.Infrastructure.Persistence.Platform;

/// <summary>Cross-cutting tables (design 6.1 "Platform"): audit.AuditLogs (Week 2), messaging.OutboxMessages and messaging.ProcessedMessages (Week 4). Week 8 adds notifications.</summary>
public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit, OutboxWriter outbox)
    : ModuleDbContext(options, dispatcher, audit, outbox)
{
    public const string Schema = "audit";

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        AuditLogMapping.Map(modelBuilder, ownsTable: true);

        // This context OWNS the messaging tables: its migration creates them (schema "messaging", set inside the mappings).
        OutboxMessageMapping.Map(modelBuilder, ownsTable: true);
        ProcessedMessageMapping.Map(modelBuilder);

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
