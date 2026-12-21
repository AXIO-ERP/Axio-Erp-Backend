using Nexora.Domain.Inventory.Events;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.Common.Messaging.Integration;

/// <summary>
/// THE list of domain events that leave the process. Adding a line here is the whole job of "publish this event":
/// the pipeline writes the outbox row, the dispatcher sends it, the catalog keeps the names honest.
/// Everything not listed stays in-process (for example Week 1's WarehouseCreated and Week 3's StockTransferCompleted).
/// </summary>
public static class IntegrationEventDefinitions
{
    public static IReadOnlyList<IntegrationEventDefinition> All() =>
    [
        // Inventory (design 22.1)
        IntegrationEventDefinition.Of<ProductCreated, ProductCreatedPayload>("inventory.product.created",
            e => new ProductCreatedPayload(e.ProductId, e.Sku, e.Name)),
        IntegrationEventDefinition.Of<StockLevelChanged, StockChangedPayload>("inventory.stock.changed",
            e => new StockChangedPayload(e.ProductId, e.WarehouseId, e.QuantityOnHand, e.QuantityReserved)),

        // Purchasing (design 8.4 and 22.1)
        IntegrationEventDefinition.Of<PurchaseRequestSubmitted, PurchaseRequestSubmittedPayload>("purchasing.pr.submitted",
            e => new PurchaseRequestSubmittedPayload(e.PurchaseRequestId, e.RequestNumber, e.RequestedByUserId, e.LineCount, e.EstimatedTotal)),
        IntegrationEventDefinition.Of<PurchaseRequestApproved, PurchaseRequestApprovedPayload>("purchasing.pr.approved",
            e => new PurchaseRequestApprovedPayload(e.PurchaseRequestId, e.RequestNumber, e.RequestedByUserId, e.ApprovedByUserId, e.ApprovedAtUtc)),
        IntegrationEventDefinition.Of<PurchaseRequestRejected, PurchaseRequestRejectedPayload>("purchasing.pr.rejected",
            e => new PurchaseRequestRejectedPayload(e.PurchaseRequestId, e.RequestNumber, e.RequestedByUserId, e.RejectedByUserId, e.Reason, e.RejectedAtUtc)),
        IntegrationEventDefinition.Of<PurchaseOrderCreated, PurchaseOrderCreatedPayload>("purchasing.po.created",
            e => new PurchaseOrderCreatedPayload(e.PurchaseOrderId, e.PoNumber, e.PurchaseRequestId, e.SupplierId, e.TotalAmount, e.LineCount, e.CreatedByUserId, e.ExpectedDeliveryDate)),
        IntegrationEventDefinition.Of<GoodsReceived, GoodsReceivedPayload>("purchasing.gr.received",
            e => new GoodsReceivedPayload(e.GoodsReceiptId, e.ReceiptNumber, e.PurchaseOrderId, e.PoNumber, e.WarehouseId, e.ReceivedByUserId, e.ReceivedAtUtc,
                e.PurchaseOrderFullyReceived, e.Lines.Select(l => new GoodsReceivedLinePayload(l.ProductId, l.Quantity)).ToList())),
        IntegrationEventDefinition.Of<SupplierInvoiceRecorded, SupplierInvoiceRecordedPayload>("purchasing.invoice.recorded",
            e => new SupplierInvoiceRecordedPayload(e.SupplierInvoiceId, e.InvoiceNumber, e.PurchaseOrderId, e.PoNumber, e.SupplierId, e.Amount, e.TaxAmount,
                e.CurrencyCode, e.InvoiceDate, e.DueDate, e.ReceivedValue, e.RecordedByUserId)),
        // PurchaseOrderCancelled is NOT listed on purpose (🟧): nobody outside Purchasing has to react, and the audit log already records it.
    ];
}
