namespace Nexora.Api.Contracts.Purchasing;

// ── Suppliers ─────────────────────────────────────────────────────────────────────────────────────
/// <summary>PUT and POST carry the same three editable fields. PerformanceScore is not here: only the Week 10 job writes it.</summary>
public sealed record SupplierRequest(string Name, string? Email, string? Phone);

// ── Purchase requests ─────────────────────────────────────────────────────────────────────────────
/// <summary>One line. The product must exist and be active; the estimated cost is what the requester expects to pay per unit.</summary>
public sealed record PurchaseRequestLineRequest(Guid ProductId, int Quantity, decimal EstimatedUnitCost);

/// <summary>
/// <c>SubmitNow</c> = true creates the request already PendingApproval (design 8.4: one POST); false (the default) leaves a Draft.
/// The requester is the caller, never a field of the body: nobody can file a request in someone else's name.
/// </summary>
public sealed record CreatePurchaseRequestRequest(IReadOnlyList<PurchaseRequestLineRequest>? Lines, bool SubmitNow = false);

/// <summary>PUT = replace all lines of a Draft. Send every line, every time.</summary>
public sealed record UpdatePurchaseRequestRequest(IReadOnlyList<PurchaseRequestLineRequest>? Lines);

/// <summary>A rejection must say why: the requester reads this sentence.</summary>
public sealed record RejectPurchaseRequestRequest(string? Reason);
