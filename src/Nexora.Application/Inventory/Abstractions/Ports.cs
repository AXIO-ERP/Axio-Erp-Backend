using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Warehouses;
using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory.Abstractions;

/// <summary>Inventory module's unit of work, implemented by InventoryDbContext.</summary>
public interface IInventoryUnitOfWork : IUnitOfWork { }

/// <summary>Write side: loads and stores Warehouse aggregates. Never calls SaveChanges.</summary>
public interface IWarehouseRepository
{
    Task<bool> CodeExistsAsync(WarehouseCode code, CancellationToken ct);
    Task<Warehouse?> GetByIdAsync(Guid id, CancellationToken ct);
    void Add(Warehouse warehouse);
}

/// <summary>Read side: projects directly to DTOs, no tracking.</summary>
public interface IWarehouseQueries
{
    Task<WarehouseDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PagedList<WarehouseDto>> ListAsync(PageQuery page, bool? isActive, CancellationToken ct);
}
