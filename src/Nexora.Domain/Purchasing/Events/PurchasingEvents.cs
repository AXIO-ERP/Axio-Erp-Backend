using Nexora.Domain.Common;

namespace Nexora.Domain.Purchasing.Events;

/// <summary>Design 8.4 sequence diagram: "publish PurchaseRequestSubmitted". Consumer (Week 8): notify the Purchasing Manager.</summary>
public sealed record PurchaseRequestSubmitted(Guid PurchaseRequestId, string RequestNumber, Guid RequestedByUserId, int LineCount, decimal EstimatedTotal) : DomainEvent;

/// <summary>Design 22.1 "PurchaseRequestApproved". Consumer (Week 8): notify the requester. Week 5 will let a PO be created from it.</summary>
public sealed record PurchaseRequestApproved(Guid PurchaseRequestId, string RequestNumber, Guid RequestedByUserId, Guid ApprovedByUserId, DateTime ApprovedAtUtc) : DomainEvent;

/// <summary>
/// 🟧 Not in design 22.1. Schema v2 has no RejectedBy column, so WHO rejected and WHY travel in this event and in the audit row.
/// </summary>
public sealed record PurchaseRequestRejected(Guid PurchaseRequestId, string RequestNumber, Guid RequestedByUserId, Guid RejectedByUserId, string Reason, DateTime RejectedAtUtc) : DomainEvent;
