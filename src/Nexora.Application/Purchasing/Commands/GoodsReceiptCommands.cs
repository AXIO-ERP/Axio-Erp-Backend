using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Purchasing.Commands;

/// <summary>
/// Design 7.3, 8.2 and 8.3: goods arrive against a purchase order. In ONE transaction: the receipt rows, the stock movement and the
/// stock balance of every line, the order's received quantities and its rolled-up status, the audit rows and the outbox rows. The
/// caller is the receiver; the warehouse is where the goods are put.
///
/// [RetryOnConcurrency]: two clerks receiving the same order, or two orders receiving the same product into the same warehouse,
/// race on a RowVersion. The loser is run again once from a clean slate; if the order has meanwhile been received past its limit,
/// the second run says so with a 422, which is the answer a person needs.
/// </summary>
[RequiresPermission(P.Purchasing.GrCreate)]
[Auditable("GoodsReceipt.Recorded")]
[RetryOnConcurrency]
public sealed record RecordGoodsReceiptCommand(Guid PurchaseOrderId, Guid WarehouseId, IReadOnlyList<GoodsReceiptLineInput> Lines) : ICommand<GoodsReceiptDto>;

public sealed class RecordGoodsReceiptCommandValidator : AbstractValidator<RecordGoodsReceiptCommand>
{
    public RecordGoodsReceiptCommandValidator()
    {
        RuleFor(x => x.PurchaseOrderId).NotEmpty();
        RuleFor(x => x.WarehouseId).NotEmpty();
        RuleFor(x => x.Lines).NotEmpty().WithMessage("A goods receipt needs at least one line.");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(PurchaseOrder.MaxLines).WithMessage($"A goods receipt has at most {PurchaseOrder.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.PurchaseOrderLineId).NotEmpty();
            line.RuleFor(l => l.Quantity).GreaterThan(0).WithMessage("A receipt line must receive at least one unit.");
        });
    }
}

public sealed class RecordGoodsReceiptCommandHandler(
    IPurchaseOrderRepository orders, IGoodsReceiptRepository receipts, IPurchasingDocumentNumbers numbers,
    IWarehouseLookup warehouses, IStockService stock, ICrossModuleTransaction transaction,
    IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<RecordGoodsReceiptCommand, GoodsReceiptDto>
{
    public const string StockReferenceType = "GoodsReceipt";

    public async Task<GoodsReceiptDto> Handle(RecordGoodsReceiptCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var now = clock.GetUtcNow().UtcDateTime;

        // Checked once per document (the stock service validates products and tracking, not warehouses).
        var warehouse = await warehouses.GetAsync(command.WarehouseId, ct)
                        ?? throw Failures.Field("WarehouseId", $"Warehouse '{command.WarehouseId}' does not exist.");
        if (!warehouse.IsActive)
            throw new ConflictException("WAREHOUSE_INACTIVE", $"Warehouse '{warehouse.Code}' is inactive; stock cannot move in or out.",
                details: [new ErrorDetail("WarehouseId", "Warehouse is inactive.")]);

        // A sequence is outside every transaction, so the number is taken before the transaction starts: a retry inside it reuses the same number.
        var number = await numbers.NextGoodsReceiptAsync(ct);

        return await transaction.RunAsync(async token =>
        {
            // Everything is LOADED inside the delegate: it may run again from a clean slate after a transient SQL error.
            // The order id is in the BODY, so an unknown one is a 400 naming the field (the Week 2 and Week 3 rule), like the warehouse above.
            var order = await orders.GetByIdAsync(command.PurchaseOrderId, token)
                        ?? throw Failures.Field("PurchaseOrderId", $"Purchase order '{command.PurchaseOrderId}' does not exist.");

            // State, quantities, roll-up: all in the aggregate. Throws a 422 before anything is booked.
            var receipt = order.Receive(number, warehouse.Id, userId, now, command.Lines);
            receipts.Add(receipt);

            // The stock side (design 22.1: in-process, same transaction). Tracked changes only: the transaction saves both modules together.
            for (var i = 0; i < receipt.Lines.Count; i++)
                await BookStockAsync(order, receipt, receipt.Lines[i], i, token);

            audit.Record("GoodsReceiptLines", receipt.Id.ToString(), oldValues: null, newValues: OrderingAudit.Describe(receipt), actorId: userId, action: "GoodsReceipt.Recorded");

            // Design 8.3 lists "StockItem.Updated" beside "GoodsReceipt.Recorded" as the audit rows of a receipt. 🟧 Stock is a ledger of immutable
            // movements (Week 3), so the row records the DELTA this receipt caused per product and warehouse, not a before/after of the StockItem row.
            foreach (var product in receipt.Lines.GroupBy(l => order.Lines.Single(x => x.Id == l.PurchaseOrderLineId).ProductId))
                audit.Record("StockItem", $"{product.Key}:{receipt.WarehouseId}", oldValues: null,
                    newValues: new { QuantityReceived = product.Sum(l => l.QuantityReceived), GoodsReceipt = receipt.ReceiptNumber },
                    actorId: userId, action: "StockItem.Updated");

            return GoodsReceiptDto.From(receipt, order);
        }, ct);
    }

    /// <summary>
    /// A serial-tracked line becomes one movement per serial number (each unit is its own row in the ledger); every other line is one movement.
    /// Whether the product REQUIRES a batch or serial numbers is Inventory's rule (design 7.4) and is enforced inside the stock service.
    /// </summary>
    private async Task BookStockAsync(PurchaseOrder order, GoodsReceipt receipt, GoodsReceiptLine line, int index, CancellationToken ct)
    {
        var productId = order.Lines.Single(l => l.Id == line.PurchaseOrderLineId).ProductId;

        try
        {
            if (line.SerialNumberIds.Count == 0)
            {
                await stock.ReceiveAsync(new StockMovementRequest(productId, receipt.WarehouseId, line.QuantityReceived, line.BatchId, null, StockReferenceType, receipt.Id), ct);
                return;
            }

            foreach (var serialId in line.SerialNumberIds)
                await stock.ReceiveAsync(new StockMovementRequest(productId, receipt.WarehouseId, 1, line.BatchId, serialId, StockReferenceType, receipt.Id), ct);
        }
        catch (NotFoundException ex)
        {
            // A batch or serial number named in the body that does not exist: a 400 naming the line (the Week 2 and Week 3 rule).
            throw Failures.Field($"Lines[{index}]", ex.Message);
        }
    }
}