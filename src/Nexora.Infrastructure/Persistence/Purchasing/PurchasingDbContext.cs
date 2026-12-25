using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Purchasing;

/// <summary>
/// The "purchasing" schema (design 6.1). Week 4 mapped suppliers and purchase requests; Week 5 adds orders, goods receipts and supplier
/// invoices. It is also an <see cref="IDiscardableUnitOfWork"/> now: a goods receipt is the first Purchasing command that is retried
/// after a lost RowVersion race, and a retry must start from rows loaded afresh.
/// </summary>
public sealed class PurchasingDbContext(DbContextOptions<PurchasingDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit, OutboxWriter outbox)
    : ModuleDbContext(options, dispatcher, audit, outbox), IPurchasingUnitOfWork, IDiscardableUnitOfWork
{
    public const string Schema = "purchasing";

    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseRequest> PurchaseRequests => Set<PurchaseRequest>();
    public DbSet<PurchaseRequestLine> PurchaseRequestLines => Set<PurchaseRequestLine>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();
    public DbSet<SupplierInvoice> SupplierInvoices => Set<SupplierInvoice>();
    public DbSet<SupplierInvoiceLine> SupplierInvoiceLines => Set<SupplierInvoiceLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Schema v2: numbers are generated from SQL SEQUENCEs, never by C# code. 🟧 Goods receipts get one too: Schema v2 requires a
        // unique ReceiptNumber and names no source for it.
        modelBuilder.HasSequence<long>(Configurations.PurchaseRequestConfiguration.NumberSequence, Schema).StartsAt(1).IncrementsBy(1);
        modelBuilder.HasSequence<long>(Configurations.PurchaseOrderConfiguration.NumberSequence, Schema).StartsAt(1).IncrementsBy(1);
        modelBuilder.HasSequence<long>(Configurations.GoodsReceiptConfiguration.NumberSequence, Schema).StartsAt(1).IncrementsBy(1);

        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(PurchasingDbContext).Assembly,
            t => t.Namespace == typeof(PurchasingDbContext).Namespace + ".Configurations");

        // Suppliers, requests, orders, receipts and invoices are audited, and their events are published: this context inserts into
        // audit.AuditLogs and messaging.OutboxMessages. Platform owns both tables.
        AuditLogMapping.Map(modelBuilder, ownsTable: false);
        OutboxMessageMapping.Map(modelBuilder, ownsTable: false);

        // Cross-module foreign keys (Schema v2) point at tables another context owns. Here they are migration-skipped stubs;
        // the constraints themselves ARE created, which is why the migrations run in the order Identity → Inventory → Purchasing → Platform.
        modelBuilder.Entity<UserRef>(b =>
        {
            b.ToTable("Users", "identity", t => t.ExcludeFromMigrations());
            b.HasKey(u => u.Id);
            b.Property(u => u.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<ProductRef>(b =>
        {
            b.ToTable("Products", "inventory", t => t.ExcludeFromMigrations());
            b.HasKey(p => p.Id);
            b.Property(p => p.Id).ValueGeneratedNever();
        });

        // Week 5: a goods receipt names the warehouse, the batch and the serial numbers it put into Inventory.
        modelBuilder.Entity<WarehouseRef>(b =>
        {
            b.ToTable("Warehouses", "inventory", t => t.ExcludeFromMigrations());
            b.HasKey(w => w.Id);
            b.Property(w => w.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<BatchRef>(b =>
        {
            b.ToTable("Batches", "inventory", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<SerialNumberRef>(b =>
        {
            b.ToTable("SerialNumbers", "inventory", t => t.ExcludeFromMigrations());
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });
    }

    /// <summary>"Forget everything you loaded." Called by the concurrency-retry behavior before it runs a failed command again.</summary>
    public void DiscardChanges() => ChangeTracker.Clear();
}

/// <summary>Stub of inventory.Products, so Purchasing can declare the foreign key without owning (or reading) the table.</summary>
internal sealed class ProductRef
{
    public Guid Id { get; private set; }
}

/// <summary>Stub of inventory.Warehouses (GoodsReceipts.WarehouseId).</summary>
internal sealed class WarehouseRef
{
    public Guid Id { get; private set; }
}

/// <summary>Stub of inventory.Batches (GoodsReceiptLines.BatchId).</summary>
internal sealed class BatchRef
{
    public Guid Id { get; private set; }
}

/// <summary>Stub of inventory.SerialNumbers (GoodsReceiptLineSerials.SerialNumberId).</summary>
internal sealed class SerialNumberRef
{
    public Guid Id { get; private set; }
}
