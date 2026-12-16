using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

namespace Nexora.Application.Purchasing;

internal static class PurchasingGuards
{
    public static Guid RequireUserId(this ICurrentUserService user) =>
        user.UserId ?? throw new UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

    /// <summary>
    /// Design 8.2: "Product exists &amp; active". A product named in a request BODY that does not exist is a 400 naming the field
    /// (the Week 2 rule for ids in a body); one that exists but is discontinued is a 409 PRODUCT_INACTIVE.
    /// </summary>
    public static async Task EnsureProductsBuyableAsync(this IProductLookup products, IReadOnlyList<PurchaseRequestLineInput> lines, CancellationToken ct)
    {
        var found = await products.GetAsync(lines.Select(l => l.ProductId).Distinct().ToList(), ct);

        for (var i = 0; i < lines.Count; i++)
        {
            if (!found.TryGetValue(lines[i].ProductId, out var product))
                throw Failures.Field($"Lines[{i}].ProductId", $"Product '{lines[i].ProductId}' does not exist.");

            if (!product.IsActive)
                throw new ConflictException("PRODUCT_INACTIVE", $"Product '{product.Sku}' is discontinued and cannot be requested.",
                    details: [new ErrorDetail($"Lines[{i}].ProductId", "Product is inactive.")]);
        }
    }

    /// <summary>
    /// 🟧 A DRAFT belongs to the person who started it: to everybody else it does not exist (404, not 403, so its existence is not
    /// even revealed). Once submitted, a request is visible to everyone who can read purchase requests.
    /// </summary>
    public static async Task<PurchaseRequest> RequireVisibleAsync(this IPurchaseRequestRepository requests, Guid id, Guid userId, CancellationToken ct)
    {
        var request = await requests.GetByIdAsync(id, ct);
        if (request is null || (request.Status == PurchaseRequestStatus.Draft && request.RequestedByUserId != userId))
            throw new NotFoundException("PurchaseRequest", id);
        return request;
    }
}
