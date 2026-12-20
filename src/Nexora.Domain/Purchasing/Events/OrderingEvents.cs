using Nexora.Domain.Common;

namespace Nexora.Domain.Purchasing.Events;

/// <summary>Design 8.3 and 22.1 "PurchaseOrderCreated". Consumers (Week 8): notify the supplier contact by e-mail, notify the requester.</summary>
public sealed record PurchaseOrderCreated(
    Guid PurchaseOrderId, string PoNumber, Guid PurchaseRequestId, Guid SupplierId,
    decimal TotalAmount, int LineCount, Guid CreatedByUserId, DateOnly? ExpectedDeliveryDate) : DomainEvent;

/// <summary>🟧 Not in design 22.1. Stays inside the process: nobody outside Purchasing has to react to a cancellation (it is in the audit log).</summary>
public sealed record PurchaseOrderCancelled(Guid PurchaseOrderId, string PoNumber, Guid CancelledByUserId) : DomainEvent;

/// <summary>One product and how many units arrived of it in this receipt (several receipt lines of the same product are added together).</summary>
public sealed record GoodsReceivedLine(Guid ProductId, int Quantity);

/// <summary>
/// Design 22.1 "GoodsReceived". The stock itself is NOT updated by consuming this message (design 22.1, important clarification):
/// Inventory is called in-process inside the same transaction. This is only the announcement, sent after the commit, for the notification
/// "PO fully received" (Week 8) and the forecasting features (Week 10).
/// </summary>
public sealed record GoodsReceived(
    Guid GoodsReceiptId, string ReceiptNumber, Guid PurchaseOrderId, string PoNumber, Guid WarehouseId,
    Guid ReceivedByUserId, DateTime ReceivedAtUtc, bool PurchaseOrderFullyReceived, IReadOnlyList<GoodsReceivedLine> Lines) : DomainEvent;

/// <summary>
/// Design 8.3 and 22.1 "SupplierInvoiceRecorded". Week 7's Finance consumer turns it into an expense Transaction. 🟧 It also carries
/// <c>ReceivedValue</c> (what the goods received so far cost at order prices) so the Week 10 anomaly check can compare it with <c>Amount</c>
/// without reading Purchasing's tables.
/// </summary>
public sealed record SupplierInvoiceRecorded(
    Guid SupplierInvoiceId, string InvoiceNumber, Guid PurchaseOrderId, string PoNumber, Guid SupplierId,
    decimal Amount, decimal TaxAmount, string CurrencyCode, DateOnly InvoiceDate, DateOnly? DueDate,
    decimal ReceivedValue, Guid RecordedByUserId) : DomainEvent;
