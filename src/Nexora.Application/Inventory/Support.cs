using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory;

internal static class InventoryGuards
{
    /// <summary>Same wording as every other Nexora use case that needs to know who is calling.</summary>
    public static Guid RequireUserId(this ICurrentUserService user) =>
        user.UserId ?? throw new Common.Exceptions.UnauthorizedException("UNAUTHORIZED", "Authentication is required.");

    /// <summary>
    /// A warehouse named in a request BODY must exist (400, naming the field: the Week 2 rule for ids in a body) and must be
    /// open for business (409 WAREHOUSE_INACTIVE). A warehouse in the URL is a plain 404 and is handled by the caller.
    /// </summary>
    public static async Task<Warehouse> RequireActiveWarehouseAsync(this IWarehouseRepository warehouses, Guid id, string field, CancellationToken ct)
    {
        var warehouse = await warehouses.GetByIdAsync(id, ct) ?? throw Failures.Field(field, $"Warehouse '{id}' does not exist.");

        if (!warehouse.IsActive)
            throw new ConflictException("WAREHOUSE_INACTIVE", $"Warehouse '{warehouse.Code}' is inactive; stock cannot move in or out.",
                details: [new ErrorDetail(field, "Warehouse is inactive.")]);

        return warehouse;
    }
}
