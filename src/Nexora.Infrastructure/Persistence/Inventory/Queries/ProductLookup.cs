using Microsoft.EntityFrameworkCore;
using Nexora.Application.Inventory.Abstractions;

namespace Nexora.Infrastructure.Persistence.Inventory.Queries;

/// <summary>Inventory's answer to "what may another module know about these products?". One query, one round trip, nothing but four columns.</summary>
internal sealed class ProductLookup(InventoryDbContext db) : IProductLookup
{
    public async Task<IReadOnlyDictionary<Guid, ProductReference>> GetAsync(IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        if (productIds.Count == 0) return new Dictionary<Guid, ProductReference>();

        // Soft-deleted products are removed by Product's global query filter. Sku is a value object, so project, then map.
        var rows = await db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Sku, p.Name, p.IsActive })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.Id, r => new ProductReference(r.Id, r.Sku.Value, r.Name, r.IsActive));
    }
}
