using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Warehouses;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Commands;

/// <summary>Fulfils Week 1's note: the Warehouse aggregate cannot see stock, so the handler enforces "no stock left" (design 7.1).</summary>
[RequiresPermission(P.Inventory.WarehouseUpdate)]
[Auditable("Warehouse.Deactivated")]
public sealed record DeactivateWarehouseCommand(Guid Id) : ICommand<WarehouseDto>;

public sealed class DeactivateWarehouseCommandHandler(IWarehouseRepository warehouses, IStockItemRepository stock, IInventoryUnitOfWork uow)
    : IRequestHandler<DeactivateWarehouseCommand, WarehouseDto>
{
    public async Task<WarehouseDto> Handle(DeactivateWarehouseCommand command, CancellationToken ct)
    {
        var warehouse = await warehouses.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Warehouse", command.Id);

        if (await stock.WarehouseHasStockAsync(warehouse.Id, ct))
            throw new ConflictException("WAREHOUSE_HAS_STOCK", "The warehouse still holds stock. Transfer or adjust it to zero first.");

        warehouse.Deactivate();                              // 422 WAREHOUSE_ALREADY_INACTIVE if it already is
        await uow.SaveChangesAsync(ct);
        return WarehouseDto.From(warehouse);
    }
}