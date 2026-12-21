namespace Nexora.Application.Common.Messaging.Integration;

/// <summary><c>purchasing.po.created</c>: design 8.3 and 22.1 "PurchaseOrderCreated". Consumers (Week 8): e-mail the supplier contact, notify the requester.</summary>
public sealed record PurchaseOrderCreatedPayload(
    Guid PurchaseOrderId, string PoNumber, Guid PurchaseRequestId, Guid SupplierId,
    decimal TotalAmount, int LineCount, Guid CreatedByUserId, DateOnly? ExpectedDeliveryDate);

/// <summary>One product and how many units of it arrived on a receipt.</summary>
public sealed record GoodsReceivedLinePayload(Guid ProductId, int Quantity);

/// <summary>
/// <c>purchasing.gr.received</c>: design 22.1 "GoodsReceived". Only the ANNOUNCEMENT. Inventory is never updated by consuming it (it was updated
/// in-process, in the same transaction, before this left the outbox). Consumers: "PO fully received" notification (Week 8), forecasting (Week 10).
/// </summary>
public sealed record GoodsReceivedPayload(
    Guid GoodsReceiptId, string ReceiptNumber, Guid PurchaseOrderId, string PoNumber, Guid WarehouseId,
    Guid ReceivedByUserId, DateTime ReceivedAtUtc, bool PurchaseOrderFullyReceived, IReadOnlyList<GoodsReceivedLinePayload> Lines);

/// <summary>
/// <c>purchasing.invoice.recorded</c>: design 8.3 and 22.1 "SupplierInvoiceRecorded". Consumer: Finance turns it into an expense (Week 7).
/// 🟧 <c>ReceivedValue</c> is what the goods received so far are worth at the prices of the order, for the Week 10 anomaly check.
/// </summary>
public sealed record SupplierInvoiceRecordedPayload(
    Guid SupplierInvoiceId, string InvoiceNumber, Guid PurchaseOrderId, string PoNumber, Guid SupplierId,
    decimal Amount, decimal TaxAmount, string CurrencyCode, DateOnly InvoiceDate, DateOnly? DueDate,
    decimal ReceivedValue, Guid RecordedByUserId);
