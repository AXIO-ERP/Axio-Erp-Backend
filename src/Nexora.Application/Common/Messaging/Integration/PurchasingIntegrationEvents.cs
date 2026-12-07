namespace Nexora.Application.Common.Messaging.Integration;

/// <summary><c>purchasing.pr.submitted</c>: design 8.4 sequence diagram ("publish PurchaseRequestSubmitted"). Consumer: notify the Purchasing Manager (Week 8).</summary>
public sealed record PurchaseRequestSubmittedPayload(Guid PurchaseRequestId, string RequestNumber, Guid RequestedByUserId, int LineCount, decimal EstimatedTotal);

/// <summary><c>purchasing.pr.approved</c>: design 22.1 "PurchaseRequestApproved". Consumers: notify the requester (Week 8).</summary>
public sealed record PurchaseRequestApprovedPayload(Guid PurchaseRequestId, string RequestNumber, Guid RequestedByUserId, Guid ApprovedByUserId, DateTime ApprovedAtUtc);

/// <summary><c>purchasing.pr.rejected</c>: 🟧 not named in design 22.1, but a rejected request must tell its requester why, so it follows the approved event's shape.</summary>
public sealed record PurchaseRequestRejectedPayload(Guid PurchaseRequestId, string RequestNumber, Guid RequestedByUserId, Guid RejectedByUserId, string Reason, DateTime RejectedAtUtc);
