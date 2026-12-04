using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Models;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Queries;

internal sealed class CategoryQueries(InventoryDbContext db) : ICategoryQueries
{
    public Task<CategoryDto?> GetByIdAsync(int id, CancellationToken ct) =>
        db.Categories.AsNoTracking().Where(c => c.Id == id)
            .Select(c => new CategoryDto(c.Id, c.Name, c.ParentCategoryId))
            .FirstOrDefaultAsync(ct);

    public async Task<PagedList<CategoryDto>> ListAsync(PageQuery page, int? parentCategoryId, CancellationToken ct)
    {
        var query = db.Categories.AsNoTracking().AsQueryable();

        if (parentCategoryId is { } parent) query = query.Where(c => c.ParentCategoryId == parent);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(c => c.Name.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var descending = page.Sort == "-name";
        var ordered = descending ? query.OrderByDescending(c => c.Name) : query.OrderBy(c => c.Name);

        var items = await ordered.ThenBy(c => c.Id).Skip(page.Skip).Take(page.SafePageSize)
            .Select(c => new CategoryDto(c.Id, c.Name, c.ParentCategoryId))
            .ToListAsync(ct);

        return new PagedList<CategoryDto>(items, page.SafePage, page.SafePageSize, total);
    }
}

internal sealed class ProductQueries(InventoryDbContext db) : IProductQueries
{
    // Project to an anonymous type, THEN map: EF cannot translate ".Sku.Value" through a value converter,
    // but it can read the converted column and hand us the value object.
    private static ProductDto ToDto(Guid id, Sku sku, string name, int categoryId, Barcode? barcode, Money price, Money cost,
        string currency, int min, bool batches, bool serials, bool active) =>
        new(id, sku.Value, name, categoryId, barcode?.Value, price.Amount, cost.Amount, currency, min, batches, serials, active);

    public async Task<ProductDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Products.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Sku, x.Name, x.CategoryId, x.Barcode, x.UnitPrice, x.UnitCost, x.CurrencyCode, x.MinStockLevel, x.TracksBatches, x.TracksSerials, x.IsActive })
            .FirstOrDefaultAsync(ct);

        return p is null ? null : ToDto(p.Id, p.Sku, p.Name, p.CategoryId, p.Barcode, p.UnitPrice, p.UnitCost, p.CurrencyCode, p.MinStockLevel, p.TracksBatches, p.TracksSerials, p.IsActive);
    }

    public async Task<ProductDto?> GetByBarcodeAsync(string barcode, CancellationToken ct)
    {
        Barcode? wanted;
        try { wanted = Barcode.CreateOptional(barcode); }
        catch (DomainException) { return null; }                       // not even a well-formed barcode: no product has it
        if (wanted is null) return null;

        var p = await db.Products.AsNoTracking().Where(x => x.Barcode == wanted)
            .Select(x => new { x.Id, x.Sku, x.Name, x.CategoryId, x.Barcode, x.UnitPrice, x.UnitCost, x.CurrencyCode, x.MinStockLevel, x.TracksBatches, x.TracksSerials, x.IsActive })
            .FirstOrDefaultAsync(ct);

        return p is null ? null : ToDto(p.Id, p.Sku, p.Name, p.CategoryId, p.Barcode, p.UnitPrice, p.UnitCost, p.CurrencyCode, p.MinStockLevel, p.TracksBatches, p.TracksSerials, p.IsActive);
    }

    public async Task<PagedList<ProductDto>> ListAsync(PageQuery page, int? categoryId, bool? isActive, CancellationToken ct)
    {
        var query = db.Products.AsNoTracking().AsQueryable();

        if (categoryId is { } category) query = query.Where(p => p.CategoryId == category);
        if (isActive is { } active) query = query.Where(p => p.IsActive == active);

        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            // 🟧 Search = part of the NAME, or the exact SKU, or the exact barcode. A partial SKU cannot be searched because the SKU
            // column is read through a value converter, which EF cannot turn into SQL LIKE. The three branches keep every
            // comparison on the converted column an equality, which EF can translate.
            var term = page.Search.Trim();
            var sku = TrySku(term);
            var barcode = TryBarcode(term);

            query = (sku, barcode) switch
            {
                (null, null) => query.Where(p => p.Name.Contains(term)),
                (not null, null) => query.Where(p => p.Name.Contains(term) || p.Sku == sku),
                (null, not null) => query.Where(p => p.Name.Contains(term) || p.Barcode == barcode),
                _ => query.Where(p => p.Name.Contains(term) || p.Sku == sku || p.Barcode == barcode)
            };
        }

        var total = await query.CountAsync(ct);

        var descending = page.Sort?.StartsWith('-') == true;
        IOrderedQueryable<Product> ordered = page.Sort?.TrimStart('-') switch
        {
            "sku" => descending ? query.OrderByDescending(p => p.Sku) : query.OrderBy(p => p.Sku),
            "price" => descending ? query.OrderByDescending(p => p.UnitPrice) : query.OrderBy(p => p.UnitPrice),
            "createdAt" => descending ? query.OrderByDescending(p => p.CreatedAtUtc) : query.OrderBy(p => p.CreatedAtUtc),
            _ => descending ? query.OrderByDescending(p => p.Name) : query.OrderBy(p => p.Name)
        };

        var rows = await ordered.ThenBy(p => p.Id).Skip(page.Skip).Take(page.SafePageSize)
            .Select(x => new { x.Id, x.Sku, x.Name, x.CategoryId, x.Barcode, x.UnitPrice, x.UnitCost, x.CurrencyCode, x.MinStockLevel, x.TracksBatches, x.TracksSerials, x.IsActive })
            .ToListAsync(ct);

        var items = rows.Select(p => ToDto(p.Id, p.Sku, p.Name, p.CategoryId, p.Barcode, p.UnitPrice, p.UnitCost, p.CurrencyCode, p.MinStockLevel, p.TracksBatches, p.TracksSerials, p.IsActive)).ToList();
        return new PagedList<ProductDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<IReadOnlyList<BatchDto>> ListBatchesAsync(Guid productId, CancellationToken ct) =>
        await db.Batches.AsNoTracking().Where(b => b.ProductId == productId)
            .OrderBy(b => b.ReceivedDate).ThenBy(b => b.BatchNumber)
            .Select(b => new BatchDto(b.Id, b.ProductId, b.BatchNumber, b.ExpirationDate, b.ReceivedDate))
            .ToListAsync(ct);

    public async Task<PagedList<SerialNumberDto>> ListSerialsAsync(Guid productId, PageQuery page, SerialStatus? status, CancellationToken ct)
    {
        var query = db.SerialNumbers.AsNoTracking().Where(s => s.ProductId == productId);

        if (status is { } st) query = query.Where(s => s.Status == st);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim().ToUpperInvariant();           // stored upper-cased
            query = query.Where(s => s.SerialValue.Contains(term));
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(s => s.SerialValue).ThenBy(s => s.Id).Skip(page.Skip).Take(page.SafePageSize)
            .Select(s => new { s.Id, s.ProductId, s.SerialValue, s.Status })
            .ToListAsync(ct);

        var items = rows.Select(s => new SerialNumberDto(s.Id, s.ProductId, s.SerialValue, s.Status.ToString())).ToList();
        return new PagedList<SerialNumberDto>(items, page.SafePage, page.SafePageSize, total);
    }

    private static Sku? TrySku(string term)
    {
        try { return Sku.Create(term); }
        catch (DomainException) { return null; }
    }

    private static Barcode? TryBarcode(string term)
    {
        try { return Barcode.CreateOptional(term); }
        catch (DomainException) { return null; }
    }
}