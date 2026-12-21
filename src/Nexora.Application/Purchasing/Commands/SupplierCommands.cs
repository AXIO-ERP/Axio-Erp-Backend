using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Purchasing.Commands;

// ───────────────────────────────────────────── Create ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.SupplierManage)]
[Auditable("Supplier.Created")]
public sealed record CreateSupplierCommand(string Name, string? Email, string? Phone) : ICommand<SupplierDto>;

public sealed class CreateSupplierCommandValidator : AbstractValidator<CreateSupplierCommand>
{
    public CreateSupplierCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Supplier.NameMaxLength);
        RuleFor(x => x.Email).MaximumLength(Supplier.EmailMaxLength);
        RuleFor(x => x.Phone).MaximumLength(Supplier.PhoneMaxLength);
    }
}

public sealed class CreateSupplierCommandHandler(ISupplierRepository suppliers, IPurchasingUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<CreateSupplierCommand, SupplierDto>
{
    public async Task<SupplierDto> Handle(CreateSupplierCommand command, CancellationToken ct)
    {
        var supplier = Supplier.Create(command.Name, command.Email, command.Phone, clock.GetUtcNow().UtcDateTime, currentUser.UserId);
        suppliers.Add(supplier);
        await uow.SaveChangesAsync(ct);
        return SupplierDto.From(supplier);
    }
}

// ───────────────────────────────────────────── Update ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.SupplierManage)]
[Auditable("Supplier.Updated")]
public sealed record UpdateSupplierCommand(Guid Id, string Name, string? Email, string? Phone) : ICommand<SupplierDto>;

public sealed class UpdateSupplierCommandValidator : AbstractValidator<UpdateSupplierCommand>
{
    public UpdateSupplierCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Supplier.NameMaxLength);
        RuleFor(x => x.Email).MaximumLength(Supplier.EmailMaxLength);
        RuleFor(x => x.Phone).MaximumLength(Supplier.PhoneMaxLength);
    }
}

public sealed class UpdateSupplierCommandHandler(ISupplierRepository suppliers, IPurchasingUnitOfWork uow)
    : IRequestHandler<UpdateSupplierCommand, SupplierDto>
{
    public async Task<SupplierDto> Handle(UpdateSupplierCommand command, CancellationToken ct)
    {
        var supplier = await suppliers.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Supplier", command.Id);
        supplier.Update(command.Name, command.Email, command.Phone);
        await uow.SaveChangesAsync(ct);
        return SupplierDto.From(supplier);
    }
}

// ───────────────────────────────────── Activate / Deactivate / Delete ─────────────────────────────────────
[RequiresPermission(P.Purchasing.SupplierManage)]
[Auditable("Supplier.Deactivated")]
public sealed record DeactivateSupplierCommand(Guid Id) : ICommand;

public sealed class DeactivateSupplierCommandHandler(ISupplierRepository suppliers, IPurchasingUnitOfWork uow) : IRequestHandler<DeactivateSupplierCommand>
{
    public async Task Handle(DeactivateSupplierCommand command, CancellationToken ct)
    {
        var supplier = await suppliers.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Supplier", command.Id);
        supplier.Deactivate();
        await uow.SaveChangesAsync(ct);
    }
}

[RequiresPermission(P.Purchasing.SupplierManage)]
[Auditable("Supplier.Activated")]
public sealed record ActivateSupplierCommand(Guid Id) : ICommand;

public sealed class ActivateSupplierCommandHandler(ISupplierRepository suppliers, IPurchasingUnitOfWork uow) : IRequestHandler<ActivateSupplierCommand>
{
    public async Task Handle(ActivateSupplierCommand command, CancellationToken ct)
    {
        var supplier = await suppliers.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Supplier", command.Id);
        supplier.Activate();
        await uow.SaveChangesAsync(ct);
    }
}

/// <summary>Soft delete. 🟧 Week 5: refused (409 <c>SUPPLIER_HAS_OPEN_ORDERS</c>) while the supplier has an order that is still waiting for goods.</summary>
[RequiresPermission(P.Purchasing.SupplierManage)]
[Auditable("Supplier.Deleted")]
public sealed record DeleteSupplierCommand(Guid Id) : ICommand;

public sealed class DeleteSupplierCommandHandler(ISupplierRepository suppliers, IPurchaseOrderRepository orders, IPurchasingUnitOfWork uow) : IRequestHandler<DeleteSupplierCommand>
{
    public async Task Handle(DeleteSupplierCommand command, CancellationToken ct)
    {
        var supplier = await suppliers.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("Supplier", command.Id);

        // 🟧 Week 5 (announced in Week 4): a supplier we are still waiting on cannot disappear. Deactivating is always possible.
        if (await orders.SupplierHasOpenOrdersAsync(supplier.Id, ct))
            throw new ConflictException("SUPPLIER_HAS_OPEN_ORDERS", "This supplier still has purchase orders waiting for goods. Receive or cancel them first, or deactivate the supplier instead.");

        supplier.Delete();
        await uow.SaveChangesAsync(ct);
    }
}
