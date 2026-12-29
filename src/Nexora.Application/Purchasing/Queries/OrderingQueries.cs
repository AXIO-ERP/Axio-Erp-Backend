using FluentValidation;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Purchasing.Queries;

file static class OrderingSorts
{
    public static readonly string[] Orders = ["createdAt", "-createdAt", "number", "-number"];
    public static readonly string[] Receipts = ["receivedAt", "-receivedAt", "number", "-number"];
    public static readonly string[] Invoices = ["createdAt", "-createdAt", "invoiceDate", "-invoiceDate", "dueDate", "-dueDate"];
    public static bool Allows(string[] allowed, string? sort) => sort is null || allowed.Contains(sort);
    public static string Message(string[] allowed) => $"Sort must be one of: {string.Join(", ", allowed)}.";
}

// ───────────────────────────────────────────── Purchase orders ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.PoRead)]
public sealed record GetPurchaseOrderByIdQuery(Guid Id) : IQuery<PurchaseOrderDto>;

public sealed class GetPurchaseOrderByIdQueryHandler(IPurchaseOrderQueries queries, IProductLookup products)
    : IRequestHandler<GetPurchaseOrderByIdQuery, PurchaseOrderDto>
{
    public async Task<PurchaseOrderDto> Handle(GetPurchaseOrderByIdQuery query, CancellationToken ct)
    {
        var dto = await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("PurchaseOrder", query.Id);
        return dto.WithProducts(await products.GetAsync(dto.Lines.Select(l => l.ProductId).Distinct().ToList(), ct));
    }
}

[RequiresPermission(P.Purchasing.PoRead)]
public sealed record ListPurchaseOrdersQuery(PageQuery Page, PurchaseOrderStatus? Status, Guid? SupplierId) : IQuery<PagedList<PurchaseOrderSummaryDto>>;

public sealed class ListPurchaseOrdersQueryValidator : AbstractValidator<ListPurchaseOrdersQuery>
{
    public ListPurchaseOrdersQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => OrderingSorts.Allows(OrderingSorts.Orders, s)).WithMessage(OrderingSorts.Message(OrderingSorts.Orders));
    }
}

public sealed class ListPurchaseOrdersQueryHandler(IPurchaseOrderQueries queries) : IRequestHandler<ListPurchaseOrdersQuery, PagedList<PurchaseOrderSummaryDto>>
{
    public Task<PagedList<PurchaseOrderSummaryDto>> Handle(ListPurchaseOrdersQuery query, CancellationToken ct) => queries.ListAsync(query.Page, query.Status, query.SupplierId, ct);
}

// ───────────────────────────────────────────── Goods receipts ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.GrRead)]
public sealed record GetGoodsReceiptByIdQuery(Guid Id) : IQuery<GoodsReceiptDto>;

public sealed class GetGoodsReceiptByIdQueryHandler(IGoodsReceiptQueries queries, IProductLookup products)
    : IRequestHandler<GetGoodsReceiptByIdQuery, GoodsReceiptDto>
{
    public async Task<GoodsReceiptDto> Handle(GetGoodsReceiptByIdQuery query, CancellationToken ct)
    {
        var dto = await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("GoodsReceipt", query.Id);
        return dto.WithProducts(await products.GetAsync(dto.Lines.Select(l => l.ProductId).Distinct().ToList(), ct));
    }
}

[RequiresPermission(P.Purchasing.GrRead)]
public sealed record ListGoodsReceiptsQuery(PageQuery Page, Guid? PurchaseOrderId) : IQuery<PagedList<GoodsReceiptSummaryDto>>;

public sealed class ListGoodsReceiptsQueryValidator : AbstractValidator<ListGoodsReceiptsQuery>
{
    public ListGoodsReceiptsQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => OrderingSorts.Allows(OrderingSorts.Receipts, s)).WithMessage(OrderingSorts.Message(OrderingSorts.Receipts));
    }
}

public sealed class ListGoodsReceiptsQueryHandler(IGoodsReceiptQueries queries) : IRequestHandler<ListGoodsReceiptsQuery, PagedList<GoodsReceiptSummaryDto>>
{
    public Task<PagedList<GoodsReceiptSummaryDto>> Handle(ListGoodsReceiptsQuery query, CancellationToken ct) => queries.ListAsync(query.Page, query.PurchaseOrderId, ct);
}

// ───────────────────────────────────────────── Supplier invoices ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.InvoiceRead)]
public sealed record GetSupplierInvoiceByIdQuery(Guid Id) : IQuery<SupplierInvoiceDto>;

public sealed class GetSupplierInvoiceByIdQueryHandler(ISupplierInvoiceQueries queries) : IRequestHandler<GetSupplierInvoiceByIdQuery, SupplierInvoiceDto>
{
    public async Task<SupplierInvoiceDto> Handle(GetSupplierInvoiceByIdQuery query, CancellationToken ct) =>
        await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("SupplierInvoice", query.Id);
}

[RequiresPermission(P.Purchasing.InvoiceRead)]
public sealed record ListSupplierInvoicesQuery(PageQuery Page, SupplierInvoiceStatus? Status, Guid? SupplierId, Guid? PurchaseOrderId) : IQuery<PagedList<SupplierInvoiceSummaryDto>>;

public sealed class ListSupplierInvoicesQueryValidator : AbstractValidator<ListSupplierInvoicesQuery>
{
    public ListSupplierInvoicesQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => OrderingSorts.Allows(OrderingSorts.Invoices, s)).WithMessage(OrderingSorts.Message(OrderingSorts.Invoices));
    }
}

public sealed class ListSupplierInvoicesQueryHandler(ISupplierInvoiceQueries queries) : IRequestHandler<ListSupplierInvoicesQuery, PagedList<SupplierInvoiceSummaryDto>>
{
    public Task<PagedList<SupplierInvoiceSummaryDto>> Handle(ListSupplierInvoicesQuery query, CancellationToken ct) =>
        queries.ListAsync(query.Page, query.Status, query.SupplierId, query.PurchaseOrderId, ct);
}