using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using Nexora.Domain.Inventory;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Inventory.Configurations;

internal sealed class StockItemConfiguration : IEntityTypeConfiguration<StockItem>
{
    public void Configure(EntityTypeBuilder<StockItem> b)
    {
        // The three CHECKs are the database's own refusal to hold impossible stock (design 7.4), even if every line of C# is bypassed.
        b.ToTable("StockItems", t => t.HasCheckConstraint("CK_StockItems_Quantities",
            "[QuantityOnHand] >= 0 AND [QuantityReserved] >= 0 AND [QuantityReserved] <= [QuantityOnHand]"));

        b.HasKey(s => s.Id);
        b.Property(s => s.Id).ValueGeneratedNever();

        b.Property(s => s.ProductId);
        b.Property(s => s.WarehouseId);
        b.Property(s => s.QuantityOnHand);
        b.Property(s => s.QuantityReserved);

        // rowversion: SQL Server changes it on EVERY update of the row. EF adds "WHERE RowVersion = @loaded" to the UPDATE,
        // so of two requests that loaded the same row, exactly one updates it; the other gets DbUpdateConcurrencyException (-> 409).
        b.Property(s => s.RowVersion).IsRowVersion();

        b.HasIndex(s => new { s.ProductId, s.WarehouseId }).IsUnique();
        b.HasIndex(s => s.WarehouseId);

        b.HasOne<Product>().WithMany().HasForeignKey(s => s.ProductId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Warehouse>().WithMany().HasForeignKey(s => s.WarehouseId).OnDelete(DeleteBehavior.NoAction);

        b.Ignore(s => s.DomainEvents);
        b.Ignore(s => s.Sellable);                                    // computed: OnHand - Reserved
    }
}

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> b)
    {
        b.ToTable("StockMovements");

        b.HasKey(m => m.Id);
        b.Property(m => m.Id).ValueGeneratedNever();

        b.Property(m => m.ProductId);
        b.Property(m => m.WarehouseId);
        b.Property(m => m.MovementType);                              // byte-backed enum -> tinyint (0 Receipt ... 5 ReservationRelease)
        b.Property(m => m.Quantity);                                  // signed
        b.Property(m => m.BatchId);
        b.Property(m => m.SerialNumberId);
        b.Property(m => m.ReferenceType).HasMaxLength(StockMovement.ReferenceTypeMaxLength).IsRequired();
        b.Property(m => m.ReferenceId);
        b.Property(m => m.OccurredAtUtc);

        // The four read paths of the ledger (Schema v2 + design 6.3).
        b.HasIndex(m => new { m.ProductId, m.WarehouseId, m.OccurredAtUtc }).HasDatabaseName("IX_StockMovements_History");
        b.HasIndex(m => new { m.WarehouseId, m.OccurredAtUtc });
        b.HasIndex(m => new { m.MovementType, m.OccurredAtUtc });    // the Week 9 demand-forecast job scans SaleDeduction by date
        b.HasIndex(m => new { m.ReferenceType, m.ReferenceId });      // "show me everything this transfer did"

        b.HasOne<Product>().WithMany().HasForeignKey(m => m.ProductId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Warehouse>().WithMany().HasForeignKey(m => m.WarehouseId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Batch>().WithMany().HasForeignKey(m => m.BatchId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<SerialNumber>().WithMany().HasForeignKey(m => m.SerialNumberId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class StockAdjustmentConfiguration : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> b)
    {
        b.ToTable("StockAdjustments");

        b.HasKey(a => a.Id);
        b.Property(a => a.Id).ValueGeneratedNever();

        b.Property(a => a.CompanyId);
        b.Property(a => a.WarehouseId);
        b.Property(a => a.ReasonCode).HasMaxLength(StockAdjustment.ReasonCodeMaxLength).IsRequired();
        b.Property(a => a.AdjustedByUserId);
        b.Property(a => a.CreatedAtUtc);

        b.HasOne<Warehouse>().WithMany().HasForeignKey(a => a.WarehouseId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<UserRef>().WithMany().HasForeignKey(a => a.AdjustedByUserId).OnDelete(DeleteBehavior.NoAction);

        // An adjustment is a record of something that already happened, not a draft: its lines are NOT cascade-deleted.
        b.HasMany(a => a.Lines).WithOne().HasForeignKey(l => l.StockAdjustmentId).OnDelete(DeleteBehavior.NoAction);
        b.Navigation(a => a.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);   // EF fills the private _lines list

        b.Ignore(a => a.DomainEvents);
    }
}

internal sealed class StockAdjustmentLineConfiguration : IEntityTypeConfiguration<StockAdjustmentLine>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentLine> b)
    {
        b.ToTable("StockAdjustmentLines", t => t.HasCheckConstraint("CK_StockAdjustmentLines_Change", "[QuantityChange] <> 0"));

        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();

        b.Property(l => l.StockAdjustmentId);
        b.Property(l => l.ProductId);
        b.Property(l => l.QuantityChange);
        b.Property(l => l.BatchId);
        b.Property(l => l.SerialNumberId);

        b.HasIndex(l => l.StockAdjustmentId);

        b.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Batch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<SerialNumber>().WithMany().HasForeignKey(l => l.SerialNumberId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class StockTransferConfiguration : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> b)
    {
        b.ToTable("StockTransfers", t => t.HasCheckConstraint("CK_StockTransfers_Different", "[FromWarehouseId] <> [ToWarehouseId]"));

        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.CompanyId);
        b.Property(x => x.FromWarehouseId);
        b.Property(x => x.ToWarehouseId);
        b.Property(x => x.Status);                                    // byte-backed enum -> tinyint
        b.Property(x => x.RequestedAtUtc);
        b.Property(x => x.CompletedAtUtc);
        b.Property(x => x.CreatedByUserId);

        // Two foreign keys to the same table: both NO ACTION (SQL Server refuses two cascade paths, and we never want one).
        b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.FromWarehouseId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.ToWarehouseId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<UserRef>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.NoAction);

        // Schema v2: lines of a transfer cascade (the transfer is the document, the lines are its body).
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.StockTransferId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class StockTransferLineConfiguration : IEntityTypeConfiguration<StockTransferLine>
{
    public void Configure(EntityTypeBuilder<StockTransferLine> b)
    {
        b.ToTable("StockTransferLines", t => t.HasCheckConstraint("CK_StockTransferLines_Quantity", "[Quantity] > 0"));

        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();

        b.Property(l => l.StockTransferId);
        b.Property(l => l.ProductId);
        b.Property(l => l.Quantity);
        b.Property(l => l.BatchId);
        b.Property(l => l.SerialNumberId);

        b.HasIndex(l => l.StockTransferId);

        b.HasOne<Product>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Batch>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<SerialNumber>().WithMany().HasForeignKey(l => l.SerialNumberId).OnDelete(DeleteBehavior.NoAction);
    }
}