using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Models;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Queries;

internal sealed class StockQueries(InventoryDbContext db) : IStockQueries
{
    public async Task<PagedList<StockLevelDto>> GetLevelsAsync(PageQuery page, StockLevelFilter filter, CancellationToken ct)
    {
        // Product's soft-delete filter applies to the join: stock of a deleted product is not listed (it cannot have any: delete refuses).
        var query =
            from s in db.StockItems.AsNoTracking()
            join p in db.Products on s.ProductId equals p.Id
            join w in db.Warehouses on s.WarehouseId equals w.Id
            select new { s.ProductId, p.Sku, ProductName = p.Name, s.WarehouseId, WarehouseCode = w.Code, s.QuantityOnHand, s.QuantityReserved };

        if (filter.ProductId is { } productId) query = query.Where(x => x.ProductId == productId);
        if (filter.WarehouseId is { } warehouseId) query = query.Where(x => x.WarehouseId == warehouseId);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(x => x.ProductName.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var descending = page.Sort?.StartsWith('-') == true;
        var ordered = page.Sort?.TrimStart('-') switch
        {
            "onHand" => descending ? query.OrderByDescending(x => x.QuantityOnHand) : query.OrderBy(x => x.QuantityOnHand),
            "sellable" => descending
                ? query.OrderByDescending(x => x.QuantityOnHand - x.QuantityReserved)
                : query.OrderBy(x => x.QuantityOnHand - x.QuantityReserved),
            _ => descending ? query.OrderByDescending(x => x.Sku) : query.OrderBy(x => x.Sku)
        };

        var rows = await ordered.ThenBy(x => x.WarehouseCode).Skip(page.Skip).Take(page.SafePageSize).ToListAsync(ct);

        var items = rows.Select(r => new StockLevelDto(r.ProductId, r.Sku.Value, r.ProductName, r.WarehouseId, r.WarehouseCode.Value,
            r.QuantityOnHand, r.QuantityReserved, r.QuantityOnHand - r.QuantityReserved)).ToList();
        return new PagedList<StockLevelDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<PagedList<LowStockDto>> GetLowStockAsync(PageQuery page, Guid? warehouseId, CancellationToken ct)
    {
        var stock = db.StockItems.AsNoTracking().AsQueryable();
        if (warehouseId is { } w) stock = stock.Where(s => s.WarehouseId == w);

        // One row per ACTIVE product that has a minimum level. A product with no StockItem row at all has sum 0, which is
        // exactly the product that most needs reordering, so the sums are correlated sub-queries, not an inner join.
        var query = db.Products.AsNoTracking()
            .Where(p => p.IsActive && p.MinStockLevel > 0)
            .Select(p => new
            {
                p.Id,
                p.Sku,
                p.Name,
                p.MinStockLevel,
                OnHand = stock.Where(s => s.ProductId == p.Id).Sum(s => (int?)s.QuantityOnHand) ?? 0,
                Reserved = stock.Where(s => s.ProductId == p.Id).Sum(s => (int?)s.QuantityReserved) ?? 0
            })
            .Where(x => x.OnHand - x.Reserved <= x.MinStockLevel);

        var total = await query.CountAsync(ct);

        // Fixed order: the most urgent first (the least sellable relative to its minimum), then by name for stable pages.
        var rows = await query.OrderBy(x => x.OnHand - x.Reserved - x.MinStockLevel).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(ct);

        var items = rows.Select(r => new LowStockDto(r.Id, r.Sku.Value, r.Name, r.MinStockLevel, r.OnHand, r.Reserved, r.OnHand - r.Reserved)).ToList();
        return new PagedList<LowStockDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<PagedList<MovementDto>> GetMovementsAsync(PageQuery page, MovementFilter filter, CancellationToken ct)
    {
        var query = db.StockMovements.AsNoTracking().AsQueryable();

        if (filter.ProductId is { } productId) query = query.Where(m => m.ProductId == productId);
        if (filter.WarehouseId is { } warehouseId) query = query.Where(m => m.WarehouseId == warehouseId);
        if (filter.Type is { } type) query = query.Where(m => m.MovementType == type);
        if (filter.FromUtc is { } from) query = query.Where(m => m.OccurredAtUtc >= from);
        if (filter.ToUtc is { } to) query = query.Where(m => m.OccurredAtUtc <= to);
        if (filter.ReferenceType is { } referenceType) query = query.Where(m => m.ReferenceType == referenceType);
        if (filter.ReferenceId is { } referenceId) query = query.Where(m => m.ReferenceId == referenceId);

        var total = await query.CountAsync(ct);

        // Newest first by default: the question is almost always "what just happened?". The id breaks ties so pages never overlap.
        var ascending = page.Sort == "occurredAt";
        var ordered = ascending ? query.OrderBy(m => m.OccurredAtUtc).ThenBy(m => m.Id) : query.OrderByDescending(m => m.OccurredAtUtc).ThenByDescending(m => m.Id);

        var rows = await ordered.Skip(page.Skip).Take(page.SafePageSize)
            .Select(m => new { m.Id, m.ProductId, m.WarehouseId, m.MovementType, m.Quantity, m.BatchId, m.SerialNumberId, m.ReferenceType, m.ReferenceId, m.OccurredAtUtc })
            .ToListAsync(ct);

        var items = rows.Select(m => new MovementDto(m.Id, m.ProductId, m.WarehouseId, m.MovementType.ToString(), m.Quantity,
            m.BatchId, m.SerialNumberId, m.ReferenceType, m.ReferenceId, m.OccurredAtUtc)).ToList();
        return new PagedList<MovementDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<StockAdjustmentDto?> GetAdjustmentAsync(Guid id, CancellationToken ct)
    {
        var adjustment = await db.StockAdjustments.AsNoTracking().Include(a => a.Lines).FirstOrDefaultAsync(a => a.Id == id, ct);
        return adjustment is null ? null : StockAdjustmentDto.From(adjustment);
    }

    public async Task<StockTransferDto?> GetTransferAsync(Guid id, CancellationToken ct)
    {
        var transfer = await db.StockTransfers.AsNoTracking().Include(t => t.Lines).FirstOrDefaultAsync(t => t.Id == id, ct);
        return transfer is null ? null : StockTransferDto.From(transfer);
    }
}