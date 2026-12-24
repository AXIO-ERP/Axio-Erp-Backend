using Microsoft.EntityFrameworkCore;
using Nexora.Application.Inventory.Abstractions;

namespace Nexora.Infrastructure.Persistence.Inventory.Queries;

/// <summary>Inventory's second read contract for other modules: "does this warehouse exist, and is it open for business?". Four columns, one round trip.</summary>
internal sealed class WarehouseLookup(InventoryDbContext db) : IWarehouseLookup
{
    public async Task<WarehouseReference?> GetAsync(Guid warehouseId, CancellationToken ct)
    {
        // Code is a value object (WarehouseCode): project the columns, then map.
        var row = await db.Warehouses.AsNoTracking()
            .Where(w => w.Id == warehouseId)
            .Select(w => new { w.Id, w.Code, w.Name, w.IsActive })
            .FirstOrDefaultAsync(ct);

        return row is null ? null : new WarehouseReference(row.Id, row.Code.Value, row.Name, row.IsActive);
    }
}
