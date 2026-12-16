using Nexora.Domain.Purchasing;

namespace Nexora.Application.Purchasing;

public sealed record SupplierDto(Guid Id, string Name, string? Email, string? Phone, decimal? PerformanceScore, bool IsActive, DateTime CreatedAtUtc)
{
    public static SupplierDto From(Supplier s) => new(s.Id, s.Name, s.Email, s.Phone, s.PerformanceScore, s.IsActive, s.CreatedAtUtc);
}

/// <summary>ProductSku and ProductName are filled in from Inventory's lookup contract, so the screen never shows a bare GUID.</summary>
public sealed record PurchaseRequestLineDto(Guid Id, Guid ProductId, string? ProductSku, string? ProductName, int Quantity, decimal EstimatedUnitCost, decimal EstimatedTotal);

public sealed record PurchaseRequestDto(
    Guid Id, string RequestNumber, Guid RequestedByUserId, string Status,
    Guid? ApprovedByUserId, DateTime? ApprovedAtUtc, string? RejectionReason,
    decimal EstimatedTotal, DateTime CreatedAtUtc, DateTime? ModifiedAtUtc,
    IReadOnlyList<PurchaseRequestLineDto> Lines)
{
    public static PurchaseRequestDto From(PurchaseRequest r) => new(
        r.Id, r.RequestNumber, r.RequestedByUserId, r.Status.ToString(), r.ApprovedByUserId, r.ApprovedAtUtc, r.RejectionReason,
        r.EstimatedTotal, r.CreatedAtUtc, r.ModifiedAtUtc,
        r.Lines.Select(l => new PurchaseRequestLineDto(l.Id, l.ProductId, null, null, l.Quantity, l.EstimatedUnitCost.Amount, l.EstimatedTotal)).ToList());
}

public sealed record PurchaseRequestSummaryDto(Guid Id, string RequestNumber, Guid RequestedByUserId, string Status, int LineCount, decimal EstimatedTotal, DateTime CreatedAtUtc);
