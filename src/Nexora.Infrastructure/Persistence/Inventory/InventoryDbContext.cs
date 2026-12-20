using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Inventory;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit, OutboxWriter outbox)
    : ModuleDbContext(options, dispatcher, audit, outbox), IInventoryUnitOfWork, IDiscardableUnitOfWork
{
    public const string Schema = "inventory";

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Batch> Batches => Set<Batch>();
    public DbSet<SerialNumber> SerialNumbers => Set<SerialNumber>();
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Auto-discover only THIS module's configurations (Warehouse from Week 1, plus everything added in Week 3).
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(InventoryDbContext).Assembly,
            t => t.Namespace == typeof(InventoryDbContext).Namespace + ".Configurations");

        // Week 3: Product, Batch and Warehouse are audited, and adjustments and transfers write explicit audit rows, so this
        // context INSERTS into audit.AuditLogs. PlatformDbContext owns the table; here it is mapped but never migrated.
        AuditLogMapping.Map(modelBuilder, ownsTable: false);

        // Week 4: ProductCreated and StockLevelChanged now leave the process. Their outbox rows are inserted by THIS context,
        // in the same transaction as the stock change, so the table is mapped here and never migrated here.
        OutboxMessageMapping.Map(modelBuilder, ownsTable: false);

        // Two documents record WHO made them, and Schema v2 has a foreign key to identity.Users. The table belongs to the
        // Identity context, so here it is the same migration-skipped stub Platform uses. The FK constraint IS created,
        // which is why Identity's migration must run before this one.
        modelBuilder.Entity<UserRef>(b =>
        {
            b.ToTable("Users", "identity", t => t.ExcludeFromMigrations());
            b.HasKey(u => u.Id);
            b.Property(u => u.Id).ValueGeneratedNever();
        });
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        // The ledger is append-only (design 7.4, Schema v2: "never UPDATE/DELETE, corrections are new rows").
        // The domain class has no member that changes a movement; this is the second wall, in case someone loads one
        // and edits it through the context.
        var tampered = ChangeTracker.Entries<StockMovement>().FirstOrDefault(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (tampered is not null)
            throw new InvalidOperationException(
                $"A stock movement is immutable. Tried to {(tampered.State == EntityState.Deleted ? "delete" : "modify")} movement {tampered.Entity.Id}: write a correcting movement instead.");

        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// "Forget everything you loaded." After a failed SaveChanges the tracked entities still hold the stale values;
    /// the concurrency-retry behavior calls this so the second attempt starts from fresh rows.
    /// </summary>
    public void DiscardChanges() => ChangeTracker.Clear();
}