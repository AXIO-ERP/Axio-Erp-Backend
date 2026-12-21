using Nexora.Application.Common.Models;
using Nexora.Domain.Purchasing;

namespace Nexora.Application.Purchasing.Abstractions;

public interface IPurchaseOrderRepository
{
    /// <summary>Tracked, with its lines. The tracked RowVersion is the concurrency token that stops two receipts over-receiving.</summary>
    Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Schema v2: PurchaseRequestId is unique on PurchaseOrders (1:0..1). Asked first so the caller gets a clear 409 before the unique index has to say no.</summary>
    Task<bool> ExistsForRequestAsync(Guid purchaseRequestId, CancellationToken ct);

    /// <summary>🟧 Issued or PartiallyReceived. A supplier with such an order cannot be deleted.</summary>
    Task<bool> SupplierHasOpenOrdersAsync(Guid supplierId, CancellationToken ct);

    void Add(PurchaseOrder order);
}

/// <summary>Receipts are created by <see cref="PurchaseOrder.Receive"/> and never changed, so the repository can only add.</summary>
public interface IGoodsReceiptRepository
{
    void Add(GoodsReceipt receipt);
}

public interface ISupplierInvoiceRepository
{
    /// <summary>Tracked, with its lines.</summary>
    Task<SupplierInvoice?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Schema v2: (SupplierId, InvoiceNumber) is unique, so the same supplier cannot bill the same number twice.</summary>
    Task<bool> ExistsAsync(Guid supplierId, string invoiceNumber, CancellationToken ct);

    void Add(SupplierInvoice invoice);
}

/// <summary>Schema v2: PO numbers come from a SQL SEQUENCE. 🟧 Goods receipts get one too (Schema v2 requires a unique ReceiptNumber and names no source).</summary>
public interface IPurchasingDocumentNumbers
{
    Task<string> NextPurchaseOrderAsync(CancellationToken ct);
    Task<string> NextGoodsReceiptAsync(CancellationToken ct);
}

public interface IPurchaseOrderQueries
{
    Task<PurchaseOrderDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PagedList<PurchaseOrderSummaryDto>> ListAsync(PageQuery page, PurchaseOrderStatus? status, Guid? supplierId, CancellationToken ct);
}

public interface IGoodsReceiptQueries
{
    Task<GoodsReceiptDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PagedList<GoodsReceiptSummaryDto>> ListAsync(PageQuery page, Guid? purchaseOrderId, CancellationToken ct);
}

public interface ISupplierInvoiceQueries
{
    Task<SupplierInvoiceDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PagedList<SupplierInvoiceSummaryDto>> ListAsync(PageQuery page, SupplierInvoiceStatus? status, Guid? supplierId, Guid? purchaseOrderId, CancellationToken ct);
}
