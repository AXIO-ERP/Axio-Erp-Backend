using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory.Warehouses;

public sealed record WarehouseDto(Guid Id, string Code, string Name, string? Address, bool IsActive)
{
    public static WarehouseDto From(Warehouse w) => new(w.Id, w.Code.Value, w.Name, w.Address, w.IsActive);
}
