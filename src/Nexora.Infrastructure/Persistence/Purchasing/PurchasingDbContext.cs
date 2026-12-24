using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Interfaces;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Platform;
using Nexora.Application.Common.Concurrency;

namespace Nexora.Infrastructure.Persistence.Purchasing;

/// <summary>The "purchasing" schema (design 6.1). Week 4 maps suppliers and purchase requests; Week 5 adds orders, receipts and invoices.</summary>
public sealed class PurchasingDbContext(DbContextOptions<PurchasingDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit, OutboxWriter outbox)
    : ModuleDbContext(options, dispatcher, audit, outbox), IPurchasingUnitOfWork, IDiscardableUnitOfWork
{
    public const string Schema = "purchasing";

    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseRequest> PurchaseRequests => Set<PurchaseRequest>();
    public DbSet<PurchaseRequestLine> PurchaseRequestLines => Set<PurchaseRequestLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Schema v2: "RequestNumber is generated from a SQL SEQUENCE". Numbers are handed out by the database, never by C# code.
        modelBuilder.HasSequence<long>(Configurations.PurchaseRequestConfiguration.NumberSequence, Schema).StartsAt(1).IncrementsBy(1);

        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(PurchasingDbContext).Assembly,
            t => t.Namespace == typeof(PurchasingDbContext).Namespace + ".Configurations");

        // PurchaseRequest and Supplier are audited, and PurchaseRequestSubmitted/Approved/Rejected are published:
        // this context inserts into audit.AuditLogs and messaging.OutboxMessages. Platform owns both tables.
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
    }

    /// <summary>
    /// Clears tracked entities so a concurrency retry starts with fresh database values.
    /// </summary>
    public void DiscardChanges() => ChangeTracker.Clear();
}

/// <summary>Stub of inventory.Products, so Purchasing can declare the foreign key without owning (or reading) the table.</summary>
internal sealed class ProductRef
{
    public Guid Id { get; private set; }
}