using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Purchasing.Configurations;

// Schema v2, purchasing.PurchaseOrders / PurchaseOrderLines / GoodsReceipts / GoodsReceiptLines / GoodsReceiptLineSerials /
// SupplierInvoices / SupplierInvoiceLines. Defaults that Schema v2 lists (CurrencyCode 'USD', QuantityReceived 0, TaxRate 0...) are not
// repeated as column defaults: the aggregates always supply every value, and the NOT NULLs and CHECKs below are the walls that matter.

internal sealed class PurchaseOrderConfiguration : IEntityTypeConfiguration<PurchaseOrder>
{
    public const string NumberSequence = "PurchaseOrderNumbers";

    public void Configure(EntityTypeBuilder<PurchaseOrder> b)
    {
        b.ToTable("PurchaseOrders");

        b.HasKey(o => o.Id);
        b.Property(o => o.Id).ValueGeneratedNever();
        b.Ignore(o => o.DomainEvents);                                       // events are never persisted

        b.Property(o => o.PoNumber).HasMaxLength(PurchaseOrder.PoNumberMaxLength).IsRequired();
        b.Property(o => o.Status).HasConversion<byte>();                     // tinyint: 0 Issued, 1 PartiallyReceived, 2 FullyReceived, 3 Cancelled
        b.Property(o => o.OrderDate).HasColumnType("date");
        b.Property(o => o.ExpectedDeliveryDate).HasColumnType("date");
        b.Property(o => o.CurrencyCode).HasColumnType("char(3)").IsRequired();

        // "Two users receiving the same PO at once must not over-receive". EVERY receipt changes this row (ModifiedAtUtc), so every
        // receipt carries "WHERE RowVersion = @original": of two clerks who loaded the same order, only the first UPDATE changes a row.
        b.Property(o => o.RowVersion).IsRowVersion();

        // Unique per company; HasFilter(null) for the same reason as PurchaseRequests: the SQL Server convention would otherwise exempt
        // every row whose CompanyId is NULL (all of them in v1) from the rule.
        b.HasIndex(o => new { o.PoNumber, o.CompanyId }).IsUnique().HasFilter(null);
        b.HasIndex(o => o.PurchaseRequestId).IsUnique().HasFilter(null).HasDatabaseName("UX_PurchaseOrders_Request");   // ERD: PR to PO is 1:0..1
        b.HasIndex(o => o.SupplierId);
        b.HasIndex(o => o.Status);

        b.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(o => o.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Same-schema foreign keys. Supplier has a soft-delete query filter: read models that show a supplier's name use IgnoreQueryFilters().
        b.HasOne<PurchaseRequest>().WithMany().HasForeignKey(o => o.PurchaseRequestId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Supplier>().WithMany().HasForeignKey(o => o.SupplierId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PurchaseOrderLineConfiguration : IEntityTypeConfiguration<PurchaseOrderLine>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderLine> b)
    {
        // Schema v2 note, verbatim: CHECK (QuantityOrdered > 0 AND (AllowOverReceipt = 1 OR QuantityReceived <= QuantityOrdered)).
        // The aggregate enforces it first (GR_EXCEEDS_ORDERED); this is the wall behind it.
        b.ToTable("PurchaseOrderLines", t => t.HasCheckConstraint("CK_PurchaseOrderLines_Quantity",
            "[QuantityOrdered] > 0 AND ([AllowOverReceipt] = 1 OR [QuantityReceived] <= [QuantityOrdered])"));

        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();

        b.Property(l => l.UnitPrice).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)").HasColumnName("UnitPrice");

        b.HasIndex(l => l.PurchaseOrderId);
        b.HasOne<ProductRef>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class GoodsReceiptConfiguration : IEntityTypeConfiguration<GoodsReceipt>
{
    public const string NumberSequence = "GoodsReceiptNumbers";

    public void Configure(EntityTypeBuilder<GoodsReceipt> b)
    {
        b.ToTable("GoodsReceipts");

        b.HasKey(r => r.Id);
        b.Property(r => r.Id).ValueGeneratedNever();

        b.Property(r => r.ReceiptNumber).HasMaxLength(GoodsReceipt.ReceiptNumberMaxLength).IsRequired();

        b.HasIndex(r => new { r.ReceiptNumber, r.CompanyId }).IsUnique().HasFilter(null);
        b.HasIndex(r => r.PurchaseOrderId);

        b.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.GoodsReceiptId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(r => r.PurchaseOrderId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<UserRef>().WithMany().HasForeignKey(r => r.ReceivedByUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<WarehouseRef>().WithMany().HasForeignKey(r => r.WarehouseId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class GoodsReceiptLineConfiguration : IEntityTypeConfiguration<GoodsReceiptLine>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptLine> b)
    {
        b.ToTable("GoodsReceiptLines", t => t.HasCheckConstraint("CK_GoodsReceiptLines_Quantity", "[QuantityReceived] > 0"));

        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();
        b.Ignore(l => l.SerialNumberIds);                                    // computed from Serials; only the rows are persisted

        b.HasIndex(l => l.GoodsReceiptId);
        b.HasIndex(l => l.PurchaseOrderLineId);

        b.HasMany(l => l.Serials).WithOne().HasForeignKey(s => s.GoodsReceiptLineId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(l => l.Serials).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(l => l.PurchaseOrderLineId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<BatchRef>().WithMany().HasForeignKey(l => l.BatchId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class GoodsReceiptLineSerialConfiguration : IEntityTypeConfiguration<GoodsReceiptLineSerial>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptLineSerial> b)
    {
        b.ToTable("GoodsReceiptLineSerials");

        b.HasKey(s => new { s.GoodsReceiptLineId, s.SerialNumberId });
        b.HasIndex(s => s.SerialNumberId).IsUnique();                        // a physical unit can arrive on exactly one receipt line, ever

        b.HasOne<SerialNumberRef>().WithMany().HasForeignKey(s => s.SerialNumberId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class SupplierInvoiceConfiguration : IEntityTypeConfiguration<SupplierInvoice>
{
    public void Configure(EntityTypeBuilder<SupplierInvoice> b)
    {
        b.ToTable("SupplierInvoices");

        b.HasKey(i => i.Id);
        b.Property(i => i.Id).ValueGeneratedNever();
        b.Ignore(i => i.DomainEvents);

        b.Property(i => i.InvoiceNumber).HasMaxLength(SupplierInvoice.InvoiceNumberMaxLength).IsRequired();
        b.Property(i => i.InvoiceDate).HasColumnType("date");
        b.Property(i => i.DueDate).HasColumnType("date");
        b.Property(i => i.TaxAmount).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)").HasColumnName("TaxAmount");
        b.Property(i => i.Amount).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)").HasColumnName("Amount");
        b.Property(i => i.CurrencyCode).HasColumnType("char(3)").IsRequired();
        b.Property(i => i.Status).HasConversion<byte>();                     // tinyint: 0 Pending, 1 Paid, 2 Disputed
        b.Property(i => i.SourceType).HasConversion<byte>();                 // tinyint: 0 Manual, 1 AiExtracted

        b.HasIndex(i => new { i.SupplierId, i.InvoiceNumber }).IsUnique().HasFilter(null);   // the same supplier cannot bill the same number twice
        b.HasIndex(i => i.PurchaseOrderId);
        b.HasIndex(i => new { i.Status, i.DueDate });

        b.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.SupplierInvoiceId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(i => i.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        b.HasOne<PurchaseOrder>().WithMany().HasForeignKey(i => i.PurchaseOrderId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Supplier>().WithMany().HasForeignKey(i => i.SupplierId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class SupplierInvoiceLineConfiguration : IEntityTypeConfiguration<SupplierInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SupplierInvoiceLine> b)
    {
        b.ToTable("SupplierInvoiceLines");

        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();

        b.Property(l => l.Description).HasMaxLength(SupplierInvoiceLine.DescriptionMaxLength).IsRequired();
        b.Property(l => l.UnitPrice).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)").HasColumnName("UnitPrice");
        b.Property(l => l.TaxRate).HasPrecision(5, 2);

        b.HasIndex(l => l.SupplierInvoiceId);

        // ProductId is NULLABLE (a line the supplier describes in its own words may match no product), so this FK is optional.
        b.HasOne<ProductRef>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.NoAction);
    }
}
