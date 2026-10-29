using Microsoft.EntityFrameworkCore;

namespace Nexora.Infrastructure.Persistence.Platform;

/// <summary>
/// ONE mapping of audit.AuditLogs, used by every module context that writes audit rows.
/// Exactly one context (PlatformDbContext) OWNS the table, meaning its migrations create it.
/// The others map it with ExcludeFromMigrations: they can INSERT into it, but never try to create it.
/// </summary>
internal static class AuditLogMapping
{
    public const string Schema = "audit";

    public static void Map(ModelBuilder modelBuilder, bool ownsTable)
    {
        modelBuilder.Entity<AuditLog>(b =>
        {
            b.ToTable("AuditLogs", Schema, t =>
            {
                if (!ownsTable) t.ExcludeFromMigrations();
            });

            b.HasKey(a => a.Id);
            b.Property(a => a.Id).ValueGeneratedOnAdd();
            b.Property(a => a.Action).HasMaxLength(100).IsRequired();
            b.Property(a => a.EntityType).HasMaxLength(100).IsRequired();
            b.Property(a => a.EntityId).HasMaxLength(100).IsRequired();
            b.Property(a => a.IpAddress).HasMaxLength(45);
            b.Property(a => a.UserAgent).HasMaxLength(300);
            // OldValues / NewValues: nvarchar(max) is the default for string, which is what Schema v2 asks for.

            // Schema v2: the entity-first index (v1 led with the nullable CompanyId, which a single-tenant query cannot seek on).
            b.HasIndex(a => new { a.EntityType, a.EntityId, a.TimestampUtc });
            b.HasIndex(a => new { a.UserId, a.TimestampUtc });
        });
    }
}
