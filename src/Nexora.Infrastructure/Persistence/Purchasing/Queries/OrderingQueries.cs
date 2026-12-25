using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Models;
using Nexora.Application.Purchasing;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

namespace Nexora.Infrastructure.Persistence.Purchasing.Queries;

/// <summary>
/// A supplier can be soft-deleted AFTER its orders are finished (the delete guard only refuses while one is open), and a finished order
/// must still say who it was with. So the name lookup ignores the soft-delete filter. Purchasing owns Suppliers: this is not a cross-module read.
/// </summary>
internal static class SupplierNames
{
    public static async Task<IReadOnlyDictionary<Guid, string>> GetAsync(PurchasingDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return new Dictionary<Guid, string>();
        var rows = await db.Suppliers.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => r.Name);
    }
}

internal sealed class PurchaseOrderQueries(PurchasingDbContext db) : IPurchaseOrderQueries
{
    public async Task<PurchaseOrderDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null) return null;

        var names = await SupplierNames.GetAsync(db, [order.SupplierId], ct);
        return PurchaseOrderDto.From(order, names.GetValueOrDefault(order.SupplierId));
    }

    public async Task<PagedList<PurchaseOrderSummaryDto>> ListAsync(PageQuery page, PurchaseOrderStatus? status, Guid? supplierId, CancellationToken ct)
    {
        var query = db.PurchaseOrders.AsNoTracking().AsQueryable();

        if (status is { } s) query = query.Where(o => o.Status == s);
        if (supplierId is { } sid) query = query.Where(o => o.SupplierId == sid);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(o => o.PoNumber.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var ordered = page.Sort switch
        {
            "createdAt" => query.OrderBy(o => o.CreatedAtUtc),
            "number" => query.OrderBy(o => o.PoNumber),
            "-number" => query.OrderByDescending(o => o.PoNumber),
            _ => query.OrderByDescending(o => o.CreatedAtUtc)                // newest first unless asked otherwise
        };

        // The page is small (SafePageSize): loading its lines to compute the total in the aggregate is cheaper than inventing SQL for
        // "sum of quantity × a value-object price".
        var rows = await ordered.ThenBy(o => o.Id).Skip(page.Skip).Take(page.SafePageSize).Include(o => o.Lines).ToListAsync(ct);
        var names = await SupplierNames.GetAsync(db, rows.Select(o => o.SupplierId).Distinct().ToList(), ct);

        var items = rows.Select(o => new PurchaseOrderSummaryDto(
            o.Id, o.PoNumber, o.SupplierId, names.GetValueOrDefault(o.SupplierId), o.Status.ToString(),
            o.OrderDate, o.ExpectedDeliveryDate, o.Lines.Count, o.TotalAmount, o.CreatedAtUtc)).ToList();
        return new PagedList<PurchaseOrderSummaryDto>(items, page.SafePage, page.SafePageSize, total);
    }
}

internal sealed class GoodsReceiptQueries(PurchasingDbContext db) : IGoodsReceiptQueries
{
    public async Task<GoodsReceiptDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var receipt = await db.GoodsReceipts.AsNoTracking().Include(r => r.Lines).ThenInclude(l => l.Serials).FirstOrDefaultAsync(r => r.Id == id, ct);
        if (receipt is null) return null;

        // The order gives the PO number, the product of each line, and the status the order is in NOW.
        var order = await db.PurchaseOrders.AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == receipt.PurchaseOrderId, ct);
        return order is null ? null : GoodsReceiptDto.From(receipt, order);
    }

    public async Task<PagedList<GoodsReceiptSummaryDto>> ListAsync(PageQuery page, Guid? purchaseOrderId, CancellationToken ct)
    {
        var query = db.GoodsReceipts.AsNoTracking().AsQueryable();

        if (purchaseOrderId is { } poId) query = query.Where(r => r.PurchaseOrderId == poId);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(r => r.ReceiptNumber.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var ordered = page.Sort switch
        {
            "receivedAt" => query.OrderBy(r => r.ReceivedAtUtc),
            "number" => query.OrderBy(r => r.ReceiptNumber),
            "-number" => query.OrderByDescending(r => r.ReceiptNumber),
            _ => query.OrderByDescending(r => r.ReceivedAtUtc)               // "-receivedAt" and the default: newest first
        };

        var rows = await ordered.ThenBy(r => r.Id).Skip(page.Skip).Take(page.SafePageSize).Include(r => r.Lines).ToListAsync(ct);

        var poIds = rows.Select(r => r.PurchaseOrderId).Distinct().ToList();
        var poNumbers = (await db.PurchaseOrders.AsNoTracking().Where(o => poIds.Contains(o.Id)).Select(o => new { o.Id, o.PoNumber }).ToListAsync(ct))
            .ToDictionary(o => o.Id, o => o.PoNumber);

        var items = rows.Select(r => new GoodsReceiptSummaryDto(
            r.Id, r.ReceiptNumber, r.PurchaseOrderId, poNumbers.GetValueOrDefault(r.PurchaseOrderId, ""), r.WarehouseId, r.ReceivedByUserId, r.ReceivedAtUtc, r.TotalQuantity)).ToList();
        return new PagedList<GoodsReceiptSummaryDto>(items, page.SafePage, page.SafePageSize, total);
    }
}

internal sealed class SupplierInvoiceQueries(PurchasingDbContext db) : ISupplierInvoiceQueries
{
    public async Task<SupplierInvoiceDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var invoice = await db.SupplierInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return null;

        var poNumber = await db.PurchaseOrders.AsNoTracking().Where(o => o.Id == invoice.PurchaseOrderId).Select(o => o.PoNumber).FirstOrDefaultAsync(ct);
        return SupplierInvoiceDto.From(invoice, poNumber);
    }

    public async Task<PagedList<SupplierInvoiceSummaryDto>> ListAsync(PageQuery page, SupplierInvoiceStatus? status, Guid? supplierId, Guid? purchaseOrderId, CancellationToken ct)
    {
        var query = db.SupplierInvoices.AsNoTracking().AsQueryable();

        if (status is { } s) query = query.Where(i => i.Status == s);
        if (supplierId is { } sid) query = query.Where(i => i.SupplierId == sid);
        if (purchaseOrderId is { } poId) query = query.Where(i => i.PurchaseOrderId == poId);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(i => i.InvoiceNumber.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var ordered = page.Sort switch
        {
            "createdAt" => query.OrderBy(i => i.CreatedAtUtc),
            "invoiceDate" => query.OrderBy(i => i.InvoiceDate),
            "-invoiceDate" => query.OrderByDescending(i => i.InvoiceDate),
            "dueDate" => query.OrderBy(i => i.DueDate),
            "-dueDate" => query.OrderByDescending(i => i.DueDate),
            _ => query.OrderByDescending(i => i.CreatedAtUtc)                // "-createdAt" and the default
        };

        // Amount is a value object (Money) mapped by a converter, so the page is read as entities and projected in memory.
        var rows = await ordered.ThenBy(i => i.Id).Skip(page.Skip).Take(page.SafePageSize).ToListAsync(ct);

        var items = rows.Select(i => new SupplierInvoiceSummaryDto(
            i.Id, i.InvoiceNumber, i.PurchaseOrderId, i.SupplierId, i.InvoiceDate, i.DueDate, i.Amount.Amount, i.Status.ToString(), i.CreatedAtUtc)).ToList();
        return new PagedList<SupplierInvoiceSummaryDto>(items, page.SafePage, page.SafePageSize, total);
    }
}
