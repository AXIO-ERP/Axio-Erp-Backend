using Microsoft.EntityFrameworkCore;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Repositories;

internal sealed class StockItemRepository(InventoryDbContext db) : IStockItemRepository
{
    public async Task<StockItem?> GetAsync(Guid productId, Guid warehouseId, CancellationToken ct)
    {
        // A row this request created and has not saved yet exists only in the change tracker, not in the database.
        // Without this look, two lines for the same product and warehouse would create TWO rows and break the unique index.
        var pending = db.StockItems.Local.FirstOrDefault(s => s.ProductId == productId && s.WarehouseId == warehouseId);
        if (pending is not null) return pending;

        return await db.StockItems.FirstOrDefaultAsync(s => s.ProductId == productId && s.WarehouseId == warehouseId, ct);
    }

    public Task<bool> ProductHasStockAsync(Guid productId, CancellationToken ct) =>
        db.StockItems.AnyAsync(s => s.ProductId == productId && s.QuantityOnHand > 0, ct);

    public Task<bool> WarehouseHasStockAsync(Guid warehouseId, CancellationToken ct) =>
        db.StockItems.AnyAsync(s => s.WarehouseId == warehouseId && s.QuantityOnHand > 0, ct);

    public void Add(StockItem item) => db.StockItems.Add(item);
}

/// <summary>Add only. There is no Update and no Remove on purpose: the ledger is append-only (design 7.4).</summary>
internal sealed class StockMovementRepository(InventoryDbContext db) : IStockMovementRepository
{
    public void Add(StockMovement movement) => db.StockMovements.Add(movement);
}

internal sealed class StockAdjustmentRepository(InventoryDbContext db) : IStockAdjustmentRepository
{
    public void Add(StockAdjustment adjustment) => db.StockAdjustments.Add(adjustment);     // the lines come with it (graph)
}

internal sealed class StockTransferRepository(InventoryDbContext db) : IStockTransferRepository
{
    public void Add(StockTransfer transfer) => db.StockTransfers.Add(transfer);
}

internal sealed class StockLedgerQueries(InventoryDbContext db) : IStockLedgerQueries
{
    public async Task<int> GetBalanceAsync(Guid productId, Guid? warehouseId, Guid? batchId, Guid? serialNumberId, CancellationToken ct)
    {
        // Types 0-3 (Receipt, SaleDeduction, Transfer, Adjustment) change what is on hand. Reservation types 4-5 are
        // informational and must be EXCLUDED from the sum (Schema v2 note on StockMovements).
        var query = db.StockMovements.AsNoTracking()
            .Where(m => m.ProductId == productId && m.MovementType <= MovementType.Adjustment);

        if (warehouseId is { } w) query = query.Where(m => m.WarehouseId == w);
        if (batchId is { } b) query = query.Where(m => m.BatchId == b);
        if (serialNumberId is { } s) query = query.Where(m => m.SerialNumberId == s);

        // SUM over zero rows is NULL in SQL, so ask for a nullable sum and turn "nothing" into 0.
        return await query.SumAsync(m => (int?)m.Quantity, ct) ?? 0;
    }
}
