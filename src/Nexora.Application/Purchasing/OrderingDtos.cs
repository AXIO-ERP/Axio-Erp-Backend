using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Purchasing;

namespace Nexora.Application.Purchasing;

// ── Purchase orders ───────────────────────────────────────────────────────────────────────────────
/// <summary>ProductSku and ProductName come from Inventory's lookup contract (like purchase request lines), never from a join across schemas.</summary>
public sealed record PurchaseOrderLineDto(
    Guid Id, Guid ProductId, string? ProductSku, string? ProductName,
    int QuantityOrdered, int QuantityReceived, int QuantityOutstanding, bool AllowOverReceipt, decimal UnitPrice, decimal LineTotal);

public sealed record PurchaseOrderDto(
    Guid Id, string PoNumber, Guid PurchaseRequestId, Guid SupplierId, string? SupplierName, string Status,
    DateOnly OrderDate, DateOnly? ExpectedDeliveryDate, string CurrencyCode, decimal TotalAmount, decimal ReceivedValue,
    DateTime CreatedAtUtc, Guid CreatedByUserId, DateTime? ModifiedAtUtc, IReadOnlyList<PurchaseOrderLineDto> Lines)
{
    public static PurchaseOrderDto From(PurchaseOrder o, string? supplierName = null, IReadOnlyDictionary<Guid, ProductReference>? products = null) => new PurchaseOrderDto(
        o.Id, o.PoNumber, o.PurchaseRequestId, o.SupplierId, supplierName, o.Status.ToString(),
        o.OrderDate, o.ExpectedDeliveryDate, o.CurrencyCode, o.TotalAmount, o.ReceivedValue,
        o.CreatedAtUtc, o.CreatedByUserId, o.ModifiedAtUtc,
        o.Lines.Select(l => new PurchaseOrderLineDto(l.Id, l.ProductId, null, null, l.QuantityOrdered, l.QuantityReceived, l.QuantityOutstanding,
            l.AllowOverReceipt, l.UnitPrice.Amount, l.LineTotal)).ToList())
        .WithProducts(products);

    public PurchaseOrderDto WithProducts(IReadOnlyDictionary<Guid, ProductReference>? found) =>
        found is null ? this : this with
        {
            Lines = Lines.Select(l => found.TryGetValue(l.ProductId, out var p) ? l with { ProductSku = p.Sku, ProductName = p.Name } : l).ToList()
        };
}

public sealed record PurchaseOrderSummaryDto(
    Guid Id, string PoNumber, Guid SupplierId, string? SupplierName, string Status,
    DateOnly OrderDate, DateOnly? ExpectedDeliveryDate, int LineCount, decimal TotalAmount, DateTime CreatedAtUtc);

// ── Goods receipts ────────────────────────────────────────────────────────────────────────────────
public sealed record GoodsReceiptLineDto(
    Guid Id, Guid PurchaseOrderLineId, Guid ProductId, string? ProductSku, string? ProductName,
    int QuantityReceived, Guid? BatchId, IReadOnlyList<Guid> SerialNumberIds);

/// <summary><c>PurchaseOrderStatus</c> is the order's status AFTER this receipt (or now, when read later): "did this delivery complete the order?"</summary>
public sealed record GoodsReceiptDto(
    Guid Id, string ReceiptNumber, Guid PurchaseOrderId, string PoNumber, string PurchaseOrderStatus,
    Guid WarehouseId, Guid ReceivedByUserId, DateTime ReceivedAtUtc, int TotalQuantity, IReadOnlyList<GoodsReceiptLineDto> Lines)
{
    public static GoodsReceiptDto From(GoodsReceipt r, PurchaseOrder order, IReadOnlyDictionary<Guid, ProductReference>? products = null) => new GoodsReceiptDto(
        r.Id, r.ReceiptNumber, r.PurchaseOrderId, order.PoNumber, order.Status.ToString(),
        r.WarehouseId, r.ReceivedByUserId, r.ReceivedAtUtc, r.TotalQuantity,
        r.Lines.Select(l => new GoodsReceiptLineDto(l.Id, l.PurchaseOrderLineId, order.Lines.Single(x => x.Id == l.PurchaseOrderLineId).ProductId,
            null, null, l.QuantityReceived, l.BatchId, l.SerialNumberIds)).ToList())
        .WithProducts(products);

    public GoodsReceiptDto WithProducts(IReadOnlyDictionary<Guid, ProductReference>? found) =>
        found is null ? this : this with
        {
            Lines = Lines.Select(l => found.TryGetValue(l.ProductId, out var p) ? l with { ProductSku = p.Sku, ProductName = p.Name } : l).ToList()
        };
}

public sealed record GoodsReceiptSummaryDto(
    Guid Id, string ReceiptNumber, Guid PurchaseOrderId, string PoNumber, Guid WarehouseId, Guid ReceivedByUserId, DateTime ReceivedAtUtc, int TotalQuantity);

// ── Supplier invoices ─────────────────────────────────────────────────────────────────────────────
public sealed record SupplierInvoiceLineDto(Guid Id, Guid? ProductId, string Description, int Quantity, decimal UnitPrice, decimal TaxRate, decimal LineTotal);

public sealed record SupplierInvoiceDto(
    Guid Id, Guid PurchaseOrderId, string? PoNumber, Guid SupplierId, string InvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate,
    decimal TaxAmount, decimal Amount, string CurrencyCode, string Status, DateTime? PaidAtUtc, string SourceType,
    DateTime CreatedAtUtc, Guid CreatedByUserId, IReadOnlyList<SupplierInvoiceLineDto> Lines)
{
    public static SupplierInvoiceDto From(SupplierInvoice i, string? poNumber = null) => new(
        i.Id, i.PurchaseOrderId, poNumber, i.SupplierId, i.InvoiceNumber, i.InvoiceDate, i.DueDate,
        i.TaxAmount.Amount, i.Amount.Amount, i.CurrencyCode, i.Status.ToString(), i.PaidAtUtc, i.SourceType.ToString(),
        i.CreatedAtUtc, i.CreatedByUserId,
        i.Lines.Select(l => new SupplierInvoiceLineDto(l.Id, l.ProductId, l.Description, l.Quantity, l.UnitPrice.Amount, l.TaxRate, l.LineTotal)).ToList());
}

public sealed record SupplierInvoiceSummaryDto(
    Guid Id, string InvoiceNumber, Guid PurchaseOrderId, Guid SupplierId, DateOnly InvoiceDate, DateOnly? DueDate, decimal Amount, string Status, DateTime CreatedAtUtc);
