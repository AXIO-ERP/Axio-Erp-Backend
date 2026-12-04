using FluentValidation;

using MediatR;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Inventory.Queries;

// Sort whitelists: the client sends a NAME, never a column. Anything else is a 400 (design 14.3), so there is nothing to inject into.
file static class Sorts
{
    public static readonly string[] Categories = ["name", "-name"];
    public static readonly string[] Products = ["name", "-name", "sku", "-sku", "price", "-price", "createdAt", "-createdAt"];

    public static bool Allows(string[] allowed, string? sort) => sort is null || allowed.Contains(sort);
    public static string Message(string[] allowed) => $"Sort must be one of: {string.Join(", ", allowed)}.";
}

// ─────────────────────────────────────────────── Categories ──────────────────────────────────────────────
[RequiresPermission(P.Inventory.CategoryRead)]
public sealed record GetCategoryByIdQuery(int Id) : IQuery<CategoryDto>;

public sealed class GetCategoryByIdQueryHandler(ICategoryQueries queries) : IRequestHandler<GetCategoryByIdQuery, CategoryDto>
{
    public async Task<CategoryDto> Handle(GetCategoryByIdQuery query, CancellationToken ct) =>
        await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("Category", query.Id);
}

[RequiresPermission(P.Inventory.CategoryRead)]
public sealed record ListCategoriesQuery(PageQuery Page, int? ParentCategoryId) : IQuery<PagedList<CategoryDto>>;

public sealed class ListCategoriesQueryValidator : AbstractValidator<ListCategoriesQuery>
{
    public ListCategoriesQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => Sorts.Allows(Sorts.Categories, s)).WithMessage(Sorts.Message(Sorts.Categories));
    }
}

public sealed class ListCategoriesQueryHandler(ICategoryQueries queries) : IRequestHandler<ListCategoriesQuery, PagedList<CategoryDto>>
{
    public Task<PagedList<CategoryDto>> Handle(ListCategoriesQuery query, CancellationToken ct) =>
        queries.ListAsync(query.Page, query.ParentCategoryId, ct);
}

// ─────────────────────────────────────────────── Products ────────────────────────────────────────────────
[RequiresPermission(P.Inventory.ProductRead)]
public sealed record GetProductByIdQuery(Guid Id) : IQuery<ProductDto>;

public sealed class GetProductByIdQueryHandler(IProductQueries queries) : IRequestHandler<GetProductByIdQuery, ProductDto>
{
    public async Task<ProductDto> Handle(GetProductByIdQuery query, CancellationToken ct) =>
        await queries.GetByIdAsync(query.Id, ct) ?? throw new NotFoundException("Product", query.Id);
}

/// <summary>The scanner's question: "which product is this barcode?" (design 14: lookups by barcode).</summary>
[RequiresPermission(P.Inventory.ProductRead)]
public sealed record GetProductByBarcodeQuery(string Barcode) : IQuery<ProductDto>;

public sealed class GetProductByBarcodeQueryValidator : AbstractValidator<GetProductByBarcodeQuery>
{
    public GetProductByBarcodeQueryValidator() => RuleFor(x => x.Barcode).NotEmpty().MaximumLength(Barcode.MaxLength);
}

public sealed class GetProductByBarcodeQueryHandler(IProductQueries queries) : IRequestHandler<GetProductByBarcodeQuery, ProductDto>
{
    public async Task<ProductDto> Handle(GetProductByBarcodeQuery query, CancellationToken ct) =>
        await queries.GetByBarcodeAsync(query.Barcode.Trim(), ct) ?? throw new NotFoundException("Product with barcode", query.Barcode);
}

[RequiresPermission(P.Inventory.ProductRead)]
public sealed record ListProductsQuery(PageQuery Page, int? CategoryId, bool? IsActive) : IQuery<PagedList<ProductDto>>;

public sealed class ListProductsQueryValidator : AbstractValidator<ListProductsQuery>
{
    public ListProductsQueryValidator()
    {
        RuleFor(x => x.Page.Search).MaximumLength(100);
        RuleFor(x => x.Page.Sort).Must(s => Sorts.Allows(Sorts.Products, s)).WithMessage(Sorts.Message(Sorts.Products));
    }
}

public sealed class ListProductsQueryHandler(IProductQueries queries) : IRequestHandler<ListProductsQuery, PagedList<ProductDto>>
{
    public Task<PagedList<ProductDto>> Handle(ListProductsQuery query, CancellationToken ct) =>
        queries.ListAsync(query.Page, query.CategoryId, query.IsActive, ct);
}

// ─────────────────────────────────────────────── Batches and serials of one product ──────────────────────
// 🟧 Reading them needs inventory.stock.read: they describe stock, and the role catalogue already gives that to every reader of stock.
[RequiresPermission(P.Inventory.StockRead)]
public sealed record ListBatchesQuery(Guid ProductId) : IQuery<IReadOnlyList<BatchDto>>;

public sealed class ListBatchesQueryHandler(IProductQueries queries) : IRequestHandler<ListBatchesQuery, IReadOnlyList<BatchDto>>
{
    public async Task<IReadOnlyList<BatchDto>> Handle(ListBatchesQuery query, CancellationToken ct)
    {
        if (await queries.GetByIdAsync(query.ProductId, ct) is null) throw new NotFoundException("Product", query.ProductId);
        return await queries.ListBatchesAsync(query.ProductId, ct);
    }
}

[RequiresPermission(P.Inventory.StockRead)]
public sealed record ListSerialsQuery(Guid ProductId, PageQuery Page, SerialStatus? Status) : IQuery<PagedList<SerialNumberDto>>;

public sealed class ListSerialsQueryValidator : AbstractValidator<ListSerialsQuery>
{
    public ListSerialsQueryValidator() => RuleFor(x => x.Page.Search).MaximumLength(100);
}

public sealed class ListSerialsQueryHandler(IProductQueries queries) : IRequestHandler<ListSerialsQuery, PagedList<SerialNumberDto>>
{
    public async Task<PagedList<SerialNumberDto>> Handle(ListSerialsQuery query, CancellationToken ct)
    {
        if (await queries.GetByIdAsync(query.ProductId, ct) is null) throw new NotFoundException("Product", query.ProductId);
        return await queries.ListSerialsAsync(query.ProductId, query.Page, query.Status, ct);
    }
}