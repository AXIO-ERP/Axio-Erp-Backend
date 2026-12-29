using FluentValidation;
using MediatR;
using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Purchasing.Commands;

// ───────────────────────────────────────── Create a purchase order ─────────────────────────────────────────
/// <summary>
/// Design 8.2 and 8.3: an Approved purchase request becomes a purchase order with an ACTIVE supplier. The lines are copied from
/// the request; <c>Lines</c> (empty is fine) only carries the optional terms (a price other than the estimate, over-receipt allowed) for products that are on it.
/// </summary>
[RequiresPermission(P.Purchasing.PoCreate)]
[Auditable("PurchaseOrder.Created")]
public sealed record CreatePurchaseOrderCommand(
    Guid PurchaseRequestId, Guid SupplierId, DateOnly? ExpectedDeliveryDate, IReadOnlyList<PurchaseOrderLineTerms> Lines) : ICommand<PurchaseOrderDto>;

public sealed class CreatePurchaseOrderCommandValidator : AbstractValidator<CreatePurchaseOrderCommand>
{
    public CreatePurchaseOrderCommandValidator()
    {
        RuleFor(x => x.PurchaseRequestId).NotEmpty();
        RuleFor(x => x.SupplierId).NotEmpty();
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(PurchaseOrder.MaxLines).WithMessage($"A purchase order has at most {PurchaseOrder.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.UnitPrice).Must(p => p is null || p >= 0m).WithMessage("The price cannot be negative.");
            line.RuleFor(l => l.UnitPrice).Must(p => p is null || decimal.Round(p.Value, Money.Scale) == p.Value).WithMessage($"The price has at most {Money.Scale} decimal places.");
        });
    }
}

public sealed class CreatePurchaseOrderCommandHandler(
    IPurchaseRequestRepository requests, ISupplierRepository suppliers, IPurchaseOrderRepository orders,
    IPurchasingDocumentNumbers numbers, IProductLookup products, IPurchasingUnitOfWork uow,
    IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<CreatePurchaseOrderCommand, PurchaseOrderDto>
{
    public async Task<PurchaseOrderDto> Handle(CreatePurchaseOrderCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var now = clock.GetUtcNow().UtcDateTime;

        // Ids in a BODY that point at nothing are a 400 naming the field (the Week 2 rule). Someone else's draft does not exist for this caller either.
        var request = await requests.GetByIdAsync(command.PurchaseRequestId, ct);
        if (request is null || (request.Status == PurchaseRequestStatus.Draft && request.RequestedByUserId != userId))
            throw Failures.Field("PurchaseRequestId", $"Purchase request '{command.PurchaseRequestId}' does not exist.");

        var supplier = await suppliers.GetByIdAsync(command.SupplierId, ct)
                       ?? throw Failures.Field("SupplierId", $"Supplier '{command.SupplierId}' does not exist.");

        var terms = command.Lines;
        for (var i = 0; i < terms.Count; i++)
            if (request.Lines.All(l => l.ProductId != terms[i].ProductId))
                throw Failures.Field($"Lines[{i}].ProductId", "This product is not on the purchase request.");

        // 1:0..1 (Schema v2): one order per request. The unique index is the wall; this is the clear message in front of it.
        if (await orders.ExistsForRequestAsync(request.Id, ct))
            throw new ConflictException("PR_ALREADY_ORDERED", "This purchase request already has a purchase order.");

        await products.EnsureProductsOrderableAsync(request.Lines.Select(l => l.ProductId).ToList(), ct);

        var number = await numbers.NextPurchaseOrderAsync(ct);
        var order = PurchaseOrder.Issue(number, request, supplier, userId, now, command.ExpectedDeliveryDate, terms);   // approved? supplier active? prices valid? (422 if not)
        orders.Add(order);

        // The root row is audited automatically; the lines are children and get an explicit row.
        audit.Record("PurchaseOrderLines", order.Id.ToString(), oldValues: null, newValues: OrderingAudit.Describe(order), actorId: userId);

        await uow.SaveChangesAsync(ct);

        var productReferences = await products.GetAsync(
            order.Lines
                .Select(l => l.ProductId)
                .Distinct()
                .ToList(),
            ct);

        return PurchaseOrderDto.From(order, supplier.Name, productReferences);
    }
}

// ───────────────────────────────────────── Cancel a purchase order ─────────────────────────────────────────
/// <summary>🟧 Design 8.1 draws a Cancelled state and no permission for it. Whoever may create orders may cancel one that has received nothing.</summary>
[RequiresPermission(P.Purchasing.PoCreate)]
[Auditable("PurchaseOrder.Cancelled")]
public sealed record CancelPurchaseOrderCommand(Guid Id) : ICommand<PurchaseOrderDto>;

public sealed class CancelPurchaseOrderCommandHandler(
    IPurchaseOrderRepository orders, ISupplierRepository suppliers, IProductLookup products, IPurchasingUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<CancelPurchaseOrderCommand, PurchaseOrderDto>
{
    public async Task<PurchaseOrderDto> Handle(CancelPurchaseOrderCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var order = await orders.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("PurchaseOrder", command.Id);

        order.Cancel(userId, clock.GetUtcNow().UtcDateTime);
        await uow.SaveChangesAsync(ct);

        var supplier = await suppliers.GetByIdAsync(order.SupplierId, ct);
        
        var productReferences = await products.GetAsync(
            order.Lines
                .Select(l => l.ProductId)
                .Distinct()
                .ToList(),
            ct);
        return PurchaseOrderDto.From(order, supplier?.Name, productReferences);    
    }
}

internal static class OrderingAudit
{
    public static object Describe(PurchaseOrder o) =>
        new { Lines = o.Lines.Select(l => new { l.ProductId, l.QuantityOrdered, UnitPrice = l.UnitPrice.Amount, l.AllowOverReceipt }).ToList() };

    public static object Describe(GoodsReceipt r) =>
        new { r.WarehouseId, Lines = r.Lines.Select(l => new { l.PurchaseOrderLineId, l.QuantityReceived, l.BatchId, l.SerialNumberIds }).ToList() };

    public static object Describe(SupplierInvoice i) =>
        new { Lines = i.Lines.Select(l => new { l.ProductId, l.Description, l.Quantity, UnitPrice = l.UnitPrice.Amount, l.TaxRate }).ToList() };
}
