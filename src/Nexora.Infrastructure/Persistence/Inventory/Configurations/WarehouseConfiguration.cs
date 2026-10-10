using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Configurations;

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> b)
    {
        b.ToTable("Warehouses");

        b.HasKey(w => w.Id);
        b.Property(w => w.Id).ValueGeneratedNever();            // the domain assigns a sequential GUID

        b.Property(w => w.CompanyId);

        b.Property(w => w.Code)
            .HasConversion(c => c.Value, v => WarehouseCode.Create(v))   // value object ⇄ string
            .HasMaxLength(WarehouseCode.MaxLength)
            .IsRequired();

        b.Property(w => w.Name).HasMaxLength(Warehouse.NameMaxLength).IsRequired();
        b.Property(w => w.Address).HasMaxLength(Warehouse.AddressMaxLength);
        b.Property(w => w.IsActive).HasDefaultValue(true);

        b.HasIndex(w => new { w.Code, w.CompanyId }).IsUnique();

        b.Ignore(w => w.DomainEvents);                          // events are never persisted
    }
}
