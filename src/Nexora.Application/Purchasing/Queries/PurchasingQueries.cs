using FluentValidation;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Purchasing.Queries;

file static class Sorts
{
    public static readonly string[] Suppliers = ["name", "-name", "createdAt", "-createdAt"];
    public static readonly string[] Requests = ["createdAt", "-createdAt", "number", "-number"];
    public static bool Allows(string[] allowed, string? sort) => sort is null || allowed.Contains(sort);
    public static string Message(string[] allowed) => $"Sort must be one of: {string.Join(", ", allowed)}.";
}

// ───────────────────────────────────────────── Suppliers ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.SupplierRead)]
public sealed record GetSupplierByIdQuery(Guid Id) : IQuery<SupplierDto>;

public sealed class GetSupplierByIdQueryHandler(ISupplierQueries queries) : IRequestHandler<GetSupplierByIdQuery, SupplierDto>
{
    public async Task<SupplierDto> Handle(GetSupplierByIdQuery query, CancellationToken ct) =>
        await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("Supplier", query.Id);
}

[RequiresPermission(P.Purchasing.SupplierRead)]
public sealed record ListSuppliersQuery(PageQuery Page, bool? IsActive) : IQuery<PagedList<SupplierDto>>;

public sealed class ListSuppliersQueryValidator : AbstractValidator<ListSuppliersQuery>
{
    public ListSuppliersQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => Sorts.Allows(Sorts.Suppliers, s)).WithMessage(Sorts.Message(Sorts.Suppliers));
    }
}

public sealed class ListSuppliersQueryHandler(ISupplierQueries queries) : IRequestHandler<ListSuppliersQuery, PagedList<SupplierDto>>
{
    public Task<PagedList<SupplierDto>> Handle(ListSuppliersQuery query, CancellationToken ct) => queries.ListAsync(query.Page, query.IsActive, ct);
}

// ───────────────────────────────────────────── Purchase requests ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.PrRead)]
public sealed record GetPurchaseRequestByIdQuery(Guid Id) : IQuery<PurchaseRequestDto>;

public sealed class GetPurchaseRequestByIdQueryHandler(IPurchaseRequestQueries queries, IProductLookup products, ICurrentUserService currentUser)
    : IRequestHandler<GetPurchaseRequestByIdQuery, PurchaseRequestDto>
{
    public async Task<PurchaseRequestDto> Handle(GetPurchaseRequestByIdQuery query, CancellationToken ct)
    {
        var viewer = currentUser.RequireUserId();
        var dto = await queries.GetByIdAsync(query.Id, viewer, ct) ?? throw new NotFoundException("PurchaseRequest", query.Id);

        // Product names come through Inventory's contract (one batched call), never through a join across schemas.
        var found = await products.GetAsync(dto.Lines.Select(l => l.ProductId).Distinct().ToList(), ct);
        return dto with
        {
            Lines = dto.Lines.Select(l => found.TryGetValue(l.ProductId, out var p) ? l with { ProductSku = p.Sku, ProductName = p.Name } : l).ToList()
        };
    }
}

[RequiresPermission(P.Purchasing.PrRead)]
public sealed record ListPurchaseRequestsQuery(PageQuery Page, PurchaseRequestStatus? Status, bool Mine) : IQuery<PagedList<PurchaseRequestSummaryDto>>;

public sealed class ListPurchaseRequestsQueryValidator : AbstractValidator<ListPurchaseRequestsQuery>
{
    public ListPurchaseRequestsQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => Sorts.Allows(Sorts.Requests, s)).WithMessage(Sorts.Message(Sorts.Requests));
    }
}

public sealed class ListPurchaseRequestsQueryHandler(IPurchaseRequestQueries queries, ICurrentUserService currentUser)
    : IRequestHandler<ListPurchaseRequestsQuery, PagedList<PurchaseRequestSummaryDto>>
{
    public Task<PagedList<PurchaseRequestSummaryDto>> Handle(ListPurchaseRequestsQuery query, CancellationToken ct) =>
        queries.ListAsync(query.Page, query.Status, query.Mine, currentUser.RequireUserId(), ct);
}