using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory.Abstractions;

namespace Nexora.Application.Purchasing;

internal static class OrderingGuards
{
    /// <summary>
    /// The products of an order come from an approved REQUEST, not from the body of this call, so a product that has disappeared since is
    /// not a 400 about a field the caller never typed: it is a 409. A discontinued product cannot be ordered (the rule that applied
    /// when the request was written, checked again at the moment money is committed).
    /// </summary>
    public static async Task EnsureProductsOrderableAsync(this IProductLookup products, IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        var found = await products.GetAsync(productIds.Distinct().ToList(), ct);

        foreach (var id in productIds.Distinct())
        {
            if (!found.TryGetValue(id, out var product))
                throw new ConflictException("PRODUCT_INACTIVE", $"Product '{id}' no longer exists and cannot be ordered.");

            if (!product.IsActive)
                throw new ConflictException("PRODUCT_INACTIVE", $"Product '{product.Sku}' is discontinued and cannot be ordered.");
        }
    }
}
