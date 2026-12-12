using Microsoft.EntityFrameworkCore;

namespace Nexora.Infrastructure.Persistence.Platform;

/// <summary>
/// ONE mapping of messaging.OutboxMessages, used by every module context that writes outbox rows (the same trick as AuditLogMapping).
/// PlatformDbContext OWNS the table (its migration creates it); the module contexts map it with ExcludeFromMigrations,
/// so a business change and its outbox row are saved by ONE SaveChanges on ONE context: one transaction, no distributed commit.
/// </summary>
internal static class OutboxMessageMapping
{
    public const string Schema = "messaging";

    public static void Map(ModelBuilder modelBuilder, bool ownsTable)
    {
        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable("OutboxMessages", Schema, t =>
            {
                if (!ownsTable) t.ExcludeFromMigrations();
            });

            b.HasKey(m => m.Id);
            b.Property(m => m.Id).ValueGeneratedNever();                  // the domain event's own id
            b.Property(m => m.Type).HasMaxLength(200).IsRequired();
            b.Property(m => m.PayloadJson).IsRequired();                   // nvarchar(max)
            b.Property(m => m.LastError).HasMaxLength(1000);
            b.Property(m => m.RetryCount).HasDefaultValue(0);

            // Schema v2: "Filtered: WHERE ProcessedAtUtc IS NULL - the dispatcher polls only unprocessed rows".
            // The index stays tiny however many rows were ever published.
            b.HasIndex(m => new { m.ProcessedAtUtc, m.CreatedAtUtc })
                .HasFilter("[ProcessedAtUtc] IS NULL")
                .HasDatabaseName("IX_OutboxMessages_Unprocessed");
        });
    }
}

/// <summary>messaging.ProcessedMessages is read and written only by PlatformDbContext (the idempotent executor), so it needs no shared mapping.</summary>
internal static class ProcessedMessageMapping
{
    public static void Map(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessedMessage>(b =>
        {
            b.ToTable("ProcessedMessages", OutboxMessageMapping.Schema);
            b.HasKey(p => new { p.MessageId, p.ConsumerName });           // Schema v2: this composite key IS the idempotency guard
            b.Property(p => p.ConsumerName).HasMaxLength(200);
            b.HasIndex(p => p.ProcessedAtUtc);                             // for the periodic cleanup
        });
    }
}
