using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Configurations;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("Categories");

        b.HasKey(c => c.Id);
        b.Property(c => c.Id).ValueGeneratedOnAdd();                 // Schema v2: int IDENTITY. The id exists only after the first save.

        b.Property(c => c.CompanyId);
        b.Property(c => c.Name).HasMaxLength(Category.NameMaxLength).IsRequired();
        b.Property(c => c.ParentCategoryId);

        b.HasIndex(c => new { c.Name, c.CompanyId }).IsUnique();
        b.HasIndex(c => c.ParentCategoryId);

        // The tree: a category may sit under another one. NO ACTION: a parent with children cannot be deleted (the handler says why first).
        b.HasOne<Category>().WithMany().HasForeignKey(c => c.ParentCategoryId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("Products", t => t.HasCheckConstraint("CK_Products_NonNegative", "[UnitPrice] >= 0 AND [UnitCost] >= 0 AND [MinStockLevel] >= 0"));

        b.HasKey(p => p.Id);
        b.Property(p => p.Id).ValueGeneratedNever();                 // the domain assigns a sequential GUID

        b.Property(p => p.CompanyId);

        b.Property(p => p.Sku)
            .HasConversion(s => s.Value, v => Sku.Create(v))         // value object <-> string
            .HasMaxLength(Sku.MaxLength)
            .IsRequired();

        b.Property(p => p.Name).HasMaxLength(Product.NameMaxLength).IsRequired();
        b.Property(p => p.CategoryId);

        b.Property(p => p.Barcode)
            .HasConversion(x => x == null ? null : x.Value, v => Barcode.CreateOptional(v))
            .HasMaxLength(Barcode.MaxLength);

        // decimal(18,4), exactly as Schema v2. The converter turns the Money value object into its amount.
        b.Property(p => p.UnitPrice).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)");
        b.Property(p => p.UnitCost).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)");

        b.Property(p => p.CurrencyCode).HasColumnType("char(3)").IsRequired();

        // The booleans have NO database default on purpose. EF treats "false" on a column with a default of 1 as "not set"
        // and would silently insert 1. The domain always sets these values itself.
        b.Property(p => p.MinStockLevel);
        b.Property(p => p.TracksBatches);
        b.Property(p => p.TracksSerials);
        b.Property(p => p.IsActive);
        b.Property(p => p.IsDeleted);

        b.Property(p => p.CreatedAtUtc);
        b.Property(p => p.CreatedByUserId);
        b.Property(p => p.ModifiedAtUtc);
        b.Property(p => p.ModifiedByUserId);

        // FILTERED unique indexes (Schema v2): a soft-deleted product frees its SKU and barcode for reuse.
        b.HasIndex(p => new { p.Sku, p.CompanyId }).IsUnique().HasDatabaseName("UX_Products_Sku").HasFilter("[IsDeleted] = 0");
        b.HasIndex(p => new { p.Barcode, p.CompanyId }).IsUnique().HasDatabaseName("UX_Products_Barcode")
            .HasFilter("[Barcode] IS NOT NULL AND [IsDeleted] = 0");
        b.HasIndex(p => p.CategoryId);

        b.HasOne<Category>().WithMany().HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.NoAction);

        b.HasQueryFilter(p => !p.IsDeleted);                          // soft delete: invisible everywhere unless a query says IgnoreQueryFilters()
        b.Ignore(p => p.DomainEvents);
    }
}

internal sealed class BatchConfiguration : IEntityTypeConfiguration<Batch>
{
    public void Configure(EntityTypeBuilder<Batch> b)
    {
        b.ToTable("Batches");

        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.ProductId);
        b.Property(x => x.BatchNumber).HasMaxLength(Batch.NumberMaxLength).IsRequired();
        b.Property(x => x.ExpirationDate).HasColumnType("date");     // DateOnly <-> date, no time-zone questions
        b.Property(x => x.ReceivedDate).HasColumnType("date");

        b.HasIndex(x => new { x.ProductId, x.BatchNumber }).IsUnique();
        b.HasIndex(x => x.ExpirationDate);                            // the Week 9 BatchExpiringSoon evaluator scans by this

        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class SerialNumberConfiguration : IEntityTypeConfiguration<SerialNumber>
{
    public void Configure(EntityTypeBuilder<SerialNumber> b)
    {
        b.ToTable("SerialNumbers");

        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();

        b.Property(x => x.ProductId);
        b.Property(x => x.SerialValue).HasMaxLength(SerialNumber.ValueMaxLength).IsRequired();
        b.Property(x => x.Status);                                    // byte-backed enum -> tinyint: 0 InStock, 1 Sold, 2 Reserved

        b.HasIndex(x => new { x.ProductId, x.SerialValue }).IsUnique();

        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
    }
}