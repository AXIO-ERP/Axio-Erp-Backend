namespace Nexora.Application.Inventory.Abstractions;

/// <summary>What another module may know about a warehouse: enough to say "it exists and is open for business".</summary>
public sealed record WarehouseReference(Guid Id, string Code, string Name, bool IsActive);

/// <summary>
/// Inventory's second public READ contract for other modules (the first is <see cref="IProductLookup"/>). Goods Receipt uses it to check the
/// warehouse the goods arrive in, without touching Inventory's domain types or tables (design 5.3 and 6.1).
/// </summary>
public interface IWarehouseLookup
{
    Task<WarehouseReference?> GetAsync(Guid warehouseId, CancellationToken ct);
}
