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
/// A manual correction of stock in ONE warehouse (design 7.4 and 7.5): a document with a reason code and one or more lines,
/// each line + (found stock) or - (damaged, lost). In Week 3 this is also how stock first reaches a shelf; Week 5's Goods
/// Receipt will use IStockService.ReceiveAsync instead.
/// </summary>
[RequiresPermission(P.Inventory.StockAdjust)]
[Auditable("Stock.Adjusted")]
[RetryOnConcurrency]
public sealed record AdjustStockCommand(Guid WarehouseId, string ReasonCode, IReadOnlyList<AdjustmentLineInput> Lines) : ICommand<StockAdjustmentDto>;

public sealed class AdjustStockCommandValidator : AbstractValidator<AdjustStockCommand>
{
    public AdjustStockCommandValidator()
    {
        RuleFor(x => x.WarehouseId).NotEmpty();
        RuleFor(x => x.ReasonCode).NotEmpty().MaximumLength(StockAdjustment.ReasonCodeMaxLength)
            .Matches(@"^[A-Za-z0-9_ ]+$").WithMessage("Reason code may contain only letters, digits and underscores.");
        RuleFor(x => x.Lines).NotEmpty().WithMessage("An adjustment needs at least one line.");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(StockAdjustment.MaxLines).WithMessage($"An adjustment has at most {StockAdjustment.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.QuantityChange).NotEqual(0).WithMessage("An adjustment line cannot change the quantity by zero.");
        });
    }
}

public sealed class AdjustStockCommandHandler(
    IWarehouseRepository warehouses, IStockService stock, IStockAdjustmentRepository adjustments,
    IInventoryUnitOfWork uow, IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<AdjustStockCommand, StockAdjustmentDto>
{
    public async Task<StockAdjustmentDto> Handle(AdjustStockCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var warehouse = await warehouses.RequireActiveWarehouseAsync(command.WarehouseId, "WarehouseId", ct);

        // The document first: its own rules (reason code, no zero lines, no duplicate lines) fail before any stock is touched.
        var adjustment = StockAdjustment.Create(warehouse.Id, command.ReasonCode, userId, clock.GetUtcNow().UtcDateTime, command.Lines);

        for (var i = 0; i < command.Lines.Count; i++)
        {
            var line = command.Lines[i];
            try
            {
                await stock.AdjustAsync(new StockMovementRequest(
                    line.ProductId, warehouse.Id, line.QuantityChange, line.BatchId, line.SerialNumberId,
                    ReferenceType: "StockAdjustment", ReferenceId: adjustment.Id), ct);
            }
            catch (InsufficientStockException ex)
            {
                throw ex.WithField($"lines[{i}].quantityChange");                // 409, and the client knows which line
            }
            catch (NotFoundException ex)
            {
                throw Failures.Field($"Lines[{i}]", ex.Message);                 // 400: a body reference that does not exist
            }
        }

        adjustments.Add(adjustment);

        // The document with its lines is one fact, so it is ONE audit row (design 24.2). The per-unit facts are the movements.
        audit.Record("StockAdjustment", adjustment.Id.ToString(), oldValues: null,
            newValues: new
            {
                adjustment.WarehouseId,
                adjustment.ReasonCode,
                Lines = adjustment.Lines.Select(l => new { l.ProductId, l.QuantityChange, l.BatchId, l.SerialNumberId }).ToList()
            },
            actorId: userId);

        await uow.SaveChangesAsync(ct);                // balances + ledger rows + document + audit row: all or nothing
        return StockAdjustmentDto.From(adjustment);
    }
}