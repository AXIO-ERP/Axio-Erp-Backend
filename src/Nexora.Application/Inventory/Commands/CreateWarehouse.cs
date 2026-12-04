using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Warehouses;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Commands;

[RequiresPermission(P.Inventory.WarehouseCreate)]
[Auditable("Warehouse.Created")]
public sealed record CreateWarehouseCommand(string Code, string Name, string? Address) : ICommand<WarehouseDto>;

public sealed class CreateWarehouseCommandValidator : AbstractValidator<CreateWarehouseCommand>
{
    public CreateWarehouseCommandValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(WarehouseCode.MaxLength)
            .Matches(@"^[A-Za-z0-9\-]+$").WithMessage("Code may contain only letters, digits and hyphens.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Warehouse.NameMaxLength);
        RuleFor(x => x.Address).MaximumLength(Warehouse.AddressMaxLength);
    }
}

public sealed class CreateWarehouseCommandHandler(IWarehouseRepository warehouses, IInventoryUnitOfWork uow)
    : IRequestHandler<CreateWarehouseCommand, WarehouseDto>
{
    public async Task<WarehouseDto> Handle(CreateWarehouseCommand command, CancellationToken ct)
    {
        var code = WarehouseCode.Create(command.Code);

        // Friendly pre-check. The unique index is still the real guard against races.
        if (await warehouses.CodeExistsAsync(code, ct))
            throw new ConflictException("WAREHOUSE_CODE_EXISTS", $"Warehouse code '{code}' is already in use.");

        var warehouse = Warehouse.Create(code, command.Name, command.Address);
        warehouses.Add(warehouse);

        await uow.SaveChangesAsync(ct);          // ONE commit per command

        return WarehouseDto.From(warehouse);
    }
}