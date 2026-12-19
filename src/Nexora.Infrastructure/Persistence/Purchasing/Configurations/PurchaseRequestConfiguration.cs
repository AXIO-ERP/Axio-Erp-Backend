using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Persistence.Purchasing.Configurations;

internal sealed class PurchaseRequestConfiguration : IEntityTypeConfiguration<PurchaseRequest>
{
    public const string NumberSequence = "PurchaseRequestNumbers";

    public void Configure(EntityTypeBuilder<PurchaseRequest> b)
    {
        // CHECK constraints from Schema v2, as database walls behind the aggregate's own checks.
        b.ToTable("PurchaseRequests", t =>
            t.HasCheckConstraint("CK_PurchaseRequests_SegregationOfDuties", "[ApprovedByUserId] IS NULL OR [ApprovedByUserId] <> [RequestedByUserId]"));

        b.HasKey(r => r.Id);
        b.Property(r => r.Id).ValueGeneratedNever();
        b.Ignore(r => r.DomainEvents);                                       // events are never persisted

        b.Property(r => r.RequestNumber).HasMaxLength(PurchaseRequest.RequestNumberMaxLength).IsRequired();
        b.Property(r => r.Status).HasConversion<byte>();                     // tinyint: 0 Draft, 1 PendingApproval, 2 Approved, 3 Rejected
        b.Property(r => r.RejectionReason).HasMaxLength(PurchaseRequest.ReasonMaxLength);

        // "Prevents double approval (409)": EF adds "WHERE RowVersion = @original" to every UPDATE, so of two managers who loaded
        // the same row only the first UPDATE changes a row; the second sees 0 rows affected → DbUpdateConcurrencyException → 409.
        b.Property(r => r.RowVersion).IsRowVersion();

        // Schema v2: unique per company. CompanyId is NULL in v1, and SQL Server treats NULLs as equal in a unique index, so this works.
        // HasFilter(null) is deliberate: the EF Core SQL Server convention would otherwise add "WHERE [CompanyId] IS NOT NULL" to a unique
        // index that contains a nullable column, which would silently exempt every v1 row from the uniqueness rule.
        b.HasIndex(r => new { r.RequestNumber, r.CompanyId }).IsUnique().HasFilter(null);
        b.HasIndex(r => new { r.Status, r.CreatedAtUtc });
        b.HasIndex(r => r.RequestedByUserId);

        b.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.PurchaseRequestId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(r => r.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);   // the aggregate fills its private list

        b.HasOne<UserRef>().WithMany().HasForeignKey(r => r.RequestedByUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<UserRef>().WithMany().HasForeignKey(r => r.ApprovedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PurchaseRequestLineConfiguration : IEntityTypeConfiguration<PurchaseRequestLine>
{
    public void Configure(EntityTypeBuilder<PurchaseRequestLine> b)
    {
        b.ToTable("PurchaseRequestLines", t => t.HasCheckConstraint("CK_PurchaseRequestLines_Quantity", "[Quantity] > 0"));

        b.HasKey(l => l.Id);
        b.Property(l => l.Id).ValueGeneratedNever();

        // Money is a value object in the domain and a decimal(18,4) column in the schema (same conversion as Product.UnitPrice).
        b.Property(l => l.EstimatedUnitCost).HasConversion(m => m.Amount, v => Money.Create(v)).HasColumnType("decimal(18,4)").HasColumnName("EstimatedUnitCost");

        b.HasIndex(l => l.PurchaseRequestId);
        b.HasOne<ProductRef>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.NoAction);
    }
}
