using Nexora.Application.Common.Models;
using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory.Abstractions;

// Write side: loads and stores aggregates. NEVER calls SaveChanges (the handler commits once).
// Read side: projects straight to DTOs, no tracking.

public interface ICategoryRepository
{
    Task<Category?> GetByIdAsync(int id, CancellationToken ct);
    Task<bool> ExistsAsync(int id, CancellationToken ct);
    Task<bool> NameExistsAsync(string name, int? exceptId, CancellationToken ct);

    /// <summary>Category id → parent id, for the whole tree. The table is small (a lookup tree), so one query is simpler than walking up with many.</summary>
    Task<IReadOnlyDictionary<int, int?>> GetParentMapAsync(CancellationToken ct);

    Task<bool> HasChildrenAsync(int id, CancellationToken ct);

    /// <summary>True if ANY product points at the category, soft-deleted ones included: the foreign key still does.</summary>
    Task<bool> HasProductsAsync(int id, CancellationToken ct);

    void Add(Category category);
    void Remove(Category category);
}

public interface IProductRepository
{
    /// <summary>Tracked. Soft-deleted products are invisible (global query filter).</summary>
    Task<Product?> GetByIdAsync(Guid id, CancellationToken ct);

    Task<bool> SkuExistsAsync(Sku sku, CancellationToken ct);
    Task<bool> BarcodeExistsAsync(Barcode barcode, Guid? exceptProductId, CancellationToken ct);
    void Add(Product product);
}

public interface IBatchRepository
{
    Task<Batch?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<bool> NumberExistsAsync(Guid productId, string batchNumber, CancellationToken ct);
    void Add(Batch batch);
}

public interface ISerialNumberRepository
{
    Task<SerialNumber?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Which of these (already normalised) serial values are taken for the product?</summary>
    Task<IReadOnlyList<string>> GetExistingValuesAsync(Guid productId, IReadOnlyCollection<string> values, CancellationToken ct);

    void AddRange(IEnumerable<SerialNumber> serials);
}

public interface ICategoryQueries
{
    Task<CategoryDto?> GetByIdAsync(int id, CancellationToken ct);
    Task<PagedList<CategoryDto>> ListAsync(PageQuery page, int? parentCategoryId, CancellationToken ct);
}

public interface IProductQueries
{
    Task<ProductDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<ProductDto?> GetByBarcodeAsync(string barcode, CancellationToken ct);
    Task<PagedList<ProductDto>> ListAsync(PageQuery page, int? categoryId, bool? isActive, CancellationToken ct);
    Task<IReadOnlyList<BatchDto>> ListBatchesAsync(Guid productId, CancellationToken ct);
    Task<PagedList<SerialNumberDto>> ListSerialsAsync(Guid productId, PageQuery page, SerialStatus? status, CancellationToken ct);
}
