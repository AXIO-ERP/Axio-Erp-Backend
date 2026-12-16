namespace Nexora.Application.Inventory.Abstractions;

/// <summary>What another module may know about a product. Deliberately small: id, SKU, name, and whether it can be bought or sold.</summary>
public sealed record ProductReference(Guid Id, string Sku, string Name, bool IsActive);

/// <summary>
/// Inventory's PUBLIC read contract for other modules (design 6.1 / 5.3: modules talk through Application contracts, never through
/// each other's tables). Purchasing uses it to check "product exists and is active" without a single EF join across schemas.
/// Soft-deleted products are not returned: to the caller they do not exist.
/// </summary>
public interface IProductLookup
{
    Task<IReadOnlyDictionary<Guid, ProductReference>> GetAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct);
}
