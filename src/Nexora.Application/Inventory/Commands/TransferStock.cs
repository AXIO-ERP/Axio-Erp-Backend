using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Commands;

/// <summary>
/// Moves stock between two warehouses (design 7.5): for every line a negative movement at the source and a positive one
/// at the destination, in ONE transaction, so stock never exists twice and never vanishes.
/// 🟧 The design names a status on the transfer, but no approval step. A transfer therefore completes in the same request.
/// </summary>
[RequiresPermission(P.Inventory.StockTransfer)]
[Auditable("Stock.Transferred")]
[RetryOnConcurrency]
public sealed record TransferStockCommand(Guid FromWarehouseId, Guid ToWarehouseId, IReadOnlyList<TransferLineInput> Lines) : ICommand<StockTransferDto>;

public sealed class TransferStockCommandValidator : AbstractValidator<TransferStockCommand>
{
    public TransferStockCommandValidator()
    {
        RuleFor(x => x.FromWarehouseId).NotEmpty();
        RuleFor(x => x.ToWarehouseId).NotEmpty().NotEqual(x => x.FromWarehouseId).WithMessage("Source and destination must be different warehouses.");
        RuleFor(x => x.Lines).NotEmpty().WithMessage("A transfer needs at least one line.");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(StockTransfer.MaxLines).WithMessage($"A transfer has at most {StockTransfer.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0).WithMessage("A transfer line quantity must be greater than zero.");
        });
    }
}

public sealed class TransferStockCommandHandler(
    IWarehouseRepository warehouses, IStockService stock, IStockTransferRepository transfers,
    IInventoryUnitOfWork uow, IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<TransferStockCommand, StockTransferDto>
{
    public async Task<StockTransferDto> Handle(TransferStockCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var now = clock.GetUtcNow().UtcDateTime;

        var from = await warehouses.RequireActiveWarehouseAsync(command.FromWarehouseId, "FromWarehouseId", ct);
        var to = await warehouses.RequireActiveWarehouseAsync(command.ToWarehouseId, "ToWarehouseId", ct);

        var transfer = StockTransfer.Create(from.Id, to.Id, userId, now, command.Lines);

        for (var i = 0; i < command.Lines.Count; i++)
        {
            try
            {
                await stock.TransferAsync(transfer.Id, from.Id, to.Id, command.Lines[i], ct);
            }
            catch (InsufficientStockException ex)
            {
                throw ex.WithField($"lines[{i}].quantity");
            }
            catch (NotFoundException ex)
            {
                throw Failures.Field($"Lines[{i}]", ex.Message);
            }
        }

        transfer.Complete(now);                              // Requested -> Completed; raises StockTransferCompleted (design 22.1)
        transfers.Add(transfer);

        audit.Record("StockTransfer", transfer.Id.ToString(), oldValues: null,
            newValues: new
            {
                transfer.FromWarehouseId,
                transfer.ToWarehouseId,
                Status = transfer.Status.ToString(),
                Lines = transfer.Lines.Select(l => new { l.ProductId, l.Quantity, l.BatchId, l.SerialNumberId }).ToList()
            },
            actorId: userId);

        await uow.SaveChangesAsync(ct);
        return StockTransferDto.From(transfer);
    }
}