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

// ───────────────────────────────────────── Record a supplier invoice ─────────────────────────────────────────
/// <summary>
/// Design 8.2 and 8.3: record the supplier's bill against a purchase order that has received goods. The supplier is the order's supplier,
/// never a field of the body. <c>Amount</c> is the grand total (tax included) exactly as printed on the invoice; the lines plus
/// <c>TaxAmount</c> must add up to it (Schema v2).
/// </summary>
[RequiresPermission(P.Purchasing.InvoiceCreate)]
[Auditable("SupplierInvoice.Recorded")]
public sealed record RecordSupplierInvoiceCommand(
    Guid PurchaseOrderId, string InvoiceNumber, DateOnly InvoiceDate, DateOnly? DueDate,
    decimal TaxAmount, decimal Amount, IReadOnlyList<SupplierInvoiceLineInput> Lines) : ICommand<SupplierInvoiceDto>;

public sealed class RecordSupplierInvoiceCommandValidator : AbstractValidator<RecordSupplierInvoiceCommand>
{
    public RecordSupplierInvoiceCommandValidator()
    {
        RuleFor(x => x.PurchaseOrderId).NotEmpty();
        RuleFor(x => x.InvoiceNumber).NotEmpty().MaximumLength(SupplierInvoice.InvoiceNumberMaxLength);
        RuleFor(x => x.InvoiceDate).NotEqual(default(DateOnly)).WithMessage("The invoice date is required.");
        RuleFor(x => x.TaxAmount).GreaterThanOrEqualTo(0m).WithMessage("The tax cannot be negative.");
        RuleFor(x => x.TaxAmount).Must(IsMoney).WithMessage($"The tax has at most {Money.Scale} decimal places.");
        RuleFor(x => x.Amount).GreaterThanOrEqualTo(0m).WithMessage("The total cannot be negative.");
        RuleFor(x => x.Amount).Must(IsMoney).WithMessage($"The total has at most {Money.Scale} decimal places.");
        RuleFor(x => x.Lines).NotEmpty().WithMessage("An invoice needs at least one line.");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(SupplierInvoice.MaxLines).WithMessage($"An invoice has at most {SupplierInvoice.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.Description).NotEmpty().MaximumLength(SupplierInvoiceLine.DescriptionMaxLength);
            line.RuleFor(l => l.Quantity).GreaterThan(0).WithMessage("A line must be for at least one unit.");
            line.RuleFor(l => l.UnitPrice).GreaterThanOrEqualTo(0m).WithMessage("The price cannot be negative.");
            line.RuleFor(l => l.UnitPrice).Must(IsMoney).WithMessage($"The price has at most {Money.Scale} decimal places.");
            line.RuleFor(l => l.TaxRate).Must(r => r >= 0m && r <= 100m).WithMessage("A tax rate is a percentage between 0 and 100.");
            line.RuleFor(l => l.TaxRate).Must(r => decimal.Round(r, 2) == r).WithMessage("A tax rate has at most 2 decimal places.");
        });
    }

    private static bool IsMoney(decimal value) => decimal.Round(value, Money.Scale) == value;
}

public sealed class RecordSupplierInvoiceCommandHandler(
    IPurchaseOrderRepository orders, ISupplierInvoiceRepository invoices, IProductLookup products,
    IPurchasingUnitOfWork uow, IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<RecordSupplierInvoiceCommand, SupplierInvoiceDto>
{
    public async Task<SupplierInvoiceDto> Handle(RecordSupplierInvoiceCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var now = clock.GetUtcNow().UtcDateTime;

        var order = await orders.GetByIdAsync(command.PurchaseOrderId, ct)
                    ?? throw Failures.Field("PurchaseOrderId", $"Purchase order '{command.PurchaseOrderId}' does not exist.");

        // A product named on an invoice line must exist (a body id that points at nothing is a 400). A discontinued one is fine: an invoice is a fact.
        var productIds = command.Lines.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).Distinct().ToList();
        var found = await products.GetAsync(productIds, ct);
        for (var i = 0; i < command.Lines.Count; i++)
            if (command.Lines[i].ProductId is { } id && !found.ContainsKey(id))
                throw Failures.Field($"Lines[{i}].ProductId", $"Product '{id}' does not exist.");

        // (SupplierId, InvoiceNumber) is unique (Schema v2). The SQL Server collation ignores case, so "inv-1" is "INV-1".
        var number = command.InvoiceNumber.Trim();
        if (await invoices.ExistsAsync(order.SupplierId, number, ct))
            throw new ConflictException("INVOICE_DUPLICATE", $"This supplier has already billed invoice number '{number}'.");

        var invoice = SupplierInvoice.Record(order, number, command.InvoiceDate, command.DueDate, command.TaxAmount, command.Amount, command.Lines, userId, now);
        invoices.Add(invoice);

        audit.Record("SupplierInvoiceLines", invoice.Id.ToString(), oldValues: null, newValues: OrderingAudit.Describe(invoice), actorId: userId);

        await uow.SaveChangesAsync(ct);
        return SupplierInvoiceDto.From(invoice, order.PoNumber);
    }
}

// ───────────────────────────────────────── Pay / dispute ─────────────────────────────────────────
/// <summary>
/// 🟧 Design 8.1 draws Pending → Paid | Disputed and names no permission or endpoint for them. Whoever records invoices (Purchasing,
/// Finance) moves them on. Recording an actual payment transaction is Finance's job in Week 7.
/// </summary>
[RequiresPermission(P.Purchasing.InvoiceCreate)]
[Auditable("SupplierInvoice.Paid")]
public sealed record MarkSupplierInvoicePaidCommand(Guid Id) : ICommand<SupplierInvoiceDto>;

public sealed class MarkSupplierInvoicePaidCommandHandler(ISupplierInvoiceRepository invoices, IPurchasingUnitOfWork uow, TimeProvider clock)
    : IRequestHandler<MarkSupplierInvoicePaidCommand, SupplierInvoiceDto>
{
    public async Task<SupplierInvoiceDto> Handle(MarkSupplierInvoicePaidCommand command, CancellationToken ct)
    {
        var invoice = await invoices.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("SupplierInvoice", command.Id);
        invoice.MarkPaid(clock.GetUtcNow().UtcDateTime);
        await uow.SaveChangesAsync(ct);
        return SupplierInvoiceDto.From(invoice);
    }
}

[RequiresPermission(P.Purchasing.InvoiceCreate)]
[Auditable("SupplierInvoice.Disputed")]
public sealed record DisputeSupplierInvoiceCommand(Guid Id) : ICommand<SupplierInvoiceDto>;

public sealed class DisputeSupplierInvoiceCommandHandler(ISupplierInvoiceRepository invoices, IPurchasingUnitOfWork uow)
    : IRequestHandler<DisputeSupplierInvoiceCommand, SupplierInvoiceDto>
{
    public async Task<SupplierInvoiceDto> Handle(DisputeSupplierInvoiceCommand command, CancellationToken ct)
    {
        var invoice = await invoices.GetByIdAsync(command.Id, ct) ?? throw new NotFoundException("SupplierInvoice", command.Id);
        invoice.Dispute();
        await uow.SaveChangesAsync(ct);
        return SupplierInvoiceDto.From(invoice);
    }
}