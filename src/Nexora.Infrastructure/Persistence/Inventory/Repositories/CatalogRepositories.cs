using Microsoft.EntityFrameworkCore;

using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Repositories;

internal sealed class CategoryRepository(InventoryDbContext db) : ICategoryRepository
{
    public Task<Category?> GetByIdAsync(int id, CancellationToken ct) => db.Categories.FirstOrDefaultAsync(c => c.Id == id, ct);

    public Task<bool> ExistsAsync(int id, CancellationToken ct) => db.Categories.AnyAsync(c => c.Id == id, ct);

    // SQL Server compares text case-insensitively with the default collation, so "Phones" and "phones" are the same name here, as in the unique index.
    public Task<bool> NameExistsAsync(string name, int? exceptId, CancellationToken ct)
    {
        var except = exceptId ?? 0;                                   // ids start at 1, so 0 excludes nothing (and avoids a NULL comparison)
        return db.Categories.AnyAsync(c => c.Name == name && c.Id != except, ct);
    }

    public async Task<IReadOnlyDictionary<int, int?>> GetParentMapAsync(CancellationToken ct) =>
        await db.Categories.AsNoTracking()
            .Select(c => new { c.Id, c.ParentCategoryId })
            .ToDictionaryAsync(c => c.Id, c => c.ParentCategoryId, ct);

    public Task<bool> HasChildrenAsync(int id, CancellationToken ct) => db.Categories.AnyAsync(c => c.ParentCategoryId == id, ct);

    // IgnoreQueryFilters: a soft-deleted product still holds the foreign key, so it still blocks the delete.
    public Task<bool> HasProductsAsync(int id, CancellationToken ct) =>
        db.Products.IgnoreQueryFilters().AnyAsync(p => p.CategoryId == id, ct);

    public void Add(Category category) => db.Categories.Add(category);

    public void Remove(Category category) => db.Categories.Remove(category);
}

internal sealed class ProductRepository(InventoryDbContext db) : IProductRepository
{
    // The global query filter hides soft-deleted products, so a deleted product is simply "not found".
    public Task<Product?> GetByIdAsync(Guid id, CancellationToken ct) => db.Products.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<bool> SkuExistsAsync(Sku sku, CancellationToken ct) => db.Products.AnyAsync(p => p.Sku == sku, ct);

    public Task<bool> BarcodeExistsAsync(Barcode barcode, Guid? exceptProductId, CancellationToken ct)
    {
        var except = exceptProductId ?? Guid.Empty;                   // no product has the empty id, so it excludes nothing
        return db.Products.AnyAsync(p => p.Barcode == barcode && p.Id != except, ct);
    }

    public void Add(Product product) => db.Products.Add(product);
}

internal sealed class BatchRepository(InventoryDbContext db) : IBatchRepository
{
    public Task<Batch?> GetByIdAsync(Guid id, CancellationToken ct) => db.Batches.FirstOrDefaultAsync(b => b.Id == id, ct);

    public Task<bool> NumberExistsAsync(Guid productId, string batchNumber, CancellationToken ct) =>
        db.Batches.AnyAsync(b => b.ProductId == productId && b.BatchNumber == batchNumber, ct);

    public void Add(Batch batch) => db.Batches.Add(batch);
}

internal sealed class SerialNumberRepository(InventoryDbContext db) : ISerialNumberRepository
{
    public Task<SerialNumber?> GetByIdAsync(Guid id, CancellationToken ct) => db.SerialNumbers.FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<string>> GetExistingValuesAsync(Guid productId, IReadOnlyCollection<string> values, CancellationToken ct)
    {
        var wanted = values.ToList();                                 // a List translates to SQL "IN (...)"
        return await db.SerialNumbers.AsNoTracking()
            .Where(s => s.ProductId == productId && wanted.Contains(s.SerialValue))
            .Select(s => s.SerialValue)
            .ToListAsync(ct);
    }

    public void AddRange(IEnumerable<SerialNumber> serials) => db.SerialNumbers.AddRange(serials);
}