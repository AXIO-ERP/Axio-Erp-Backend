using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Purchasing.Configurations;

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> b)
    {
        b.ToTable("Suppliers");
        b.HasKey(s => s.Id);
        b.Property(s => s.Id).ValueGeneratedNever();                        // the aggregate assigns a sequential GUID
        b.Ignore(s => s.DomainEvents);                                      // events are never persisted (the outbox row is the record)

        b.Property(s => s.Name).HasMaxLength(Supplier.NameMaxLength).IsRequired();
        b.Property(s => s.Email).HasMaxLength(Supplier.EmailMaxLength);
        b.Property(s => s.Phone).HasMaxLength(Supplier.PhoneMaxLength);
        b.Property(s => s.PerformanceScore).HasPrecision(5, 2);              // Schema v2: decimal(5,2), AI-computed
        // The booleans have NO database default on purpose (the same lesson as Product in Week 3): EF treats "false" on a column whose
        // default is 1 as "not set" and would silently insert 1. The aggregate always sets both flags itself.
        b.Property(s => s.IsActive);
        b.Property(s => s.IsDeleted);

        b.HasIndex(s => s.Name);                                             // Schema v2: index on Name (not unique)

        // Soft delete: a deleted supplier is invisible to every query. One filter, here, instead of "WHERE IsDeleted = 0" everywhere.
        b.HasQueryFilter(s => !s.IsDeleted);

        b.HasOne<UserRef>().WithMany().HasForeignKey(s => s.CreatedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}
