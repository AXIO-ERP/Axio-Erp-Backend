using Microsoft.EntityFrameworkCore;

using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Repositories;

internal sealed class WarehouseRepository(InventoryDbContext db) : IWarehouseRepository
{
    public Task<bool> CodeExistsAsync(WarehouseCode code, CancellationToken ct) =>
        db.Warehouses.AnyAsync(w => w.Code == code, ct);

    public Task<Warehouse?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.Warehouses.FirstOrDefaultAsync(w => w.Id == id, ct);

    public void Add(Warehouse warehouse) => db.Warehouses.Add(warehouse);
}