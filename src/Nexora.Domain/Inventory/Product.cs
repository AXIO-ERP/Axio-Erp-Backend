using Nexora.Domain.Common;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.Inventory;

/// <summary>
/// A catalogue entry: what we sell or stock. Quantities do NOT live here (they belong to StockItem, one per warehouse),
/// which is why this aggregate never loads or locks stock rows.
/// </summary>
public sealed class Product : AggregateRoot<Guid>, IAuditedEntity
{
    public const int NameMaxLength = 200;
    public const string DefaultCurrency = "USD";                  // A-9: one currency for the whole project

    private Product() { Sku = null!; Name = null!; UnitPrice = null!; UnitCost = null!; CurrencyCode = null!; }   // EF Core only

    private Product(Guid id) : base(id) { Sku = null!; Name = null!; UnitPrice = null!; UnitCost = null!; CurrencyCode = null!; }

    public Guid? CompanyId { get; private set; }                  // reserved (A-1); never filtered
    public Sku Sku { get; private set; }
    public string Name { get; private set; }
    public int CategoryId { get; private set; }                   // a plain id: no navigation to Category (one aggregate, one boundary)
    public Barcode? Barcode { get; private set; }
    public Money UnitPrice { get; private set; }
    public Money UnitCost { get; private set; }
    public string CurrencyCode { get; private set; }
    public int MinStockLevel { get; private set; }
    public bool TracksBatches { get; private set; }
    public bool TracksSerials { get; private set; }
    public bool IsActive { get; private set; }                    // false = discontinued: kept, but cannot be reserved or sold
    public bool IsDeleted { get; private set; }                   // soft delete: frees the SKU and barcode for reuse
    public DateTime CreatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public DateTime? ModifiedAtUtc { get; private set; }
    public Guid? ModifiedByUserId { get; private set; }

    public static Product Create(Sku sku, string name, int categoryId, Barcode? barcode, Money unitPrice, Money unitCost,
        int minStockLevel, bool tracksBatches, bool tracksSerials, DateTime nowUtc, Guid? userId)
    {
        var product = new Product(SequentialGuid.New())
        {
            Sku = sku,
            Name = RequireName(name),
            CategoryId = RequireCategory(categoryId),
            Barcode = barcode,
            UnitPrice = unitPrice,
            UnitCost = unitCost,
            CurrencyCode = DefaultCurrency,
            MinStockLevel = RequireMinStock(minStockLevel),
            // 🟧 Tracking flags are fixed at creation. Flipping them later would leave movements that were recorded
            // without a batch or serial in a product that now demands one.
            TracksBatches = tracksBatches,
            TracksSerials = tracksSerials,
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = userId
        };

        product.Raise(new ProductCreated(product.Id, sku.Value, product.Name));
        return product;
    }

    /// <summary>The SKU is deliberately absent: it is the product's identity for the business and never changes (🟧).</summary>
    public void UpdateDetails(string name, int categoryId, Barcode? barcode, int minStockLevel, DateTime nowUtc, Guid? userId)
    {
        EnsureNotDeleted();
        Name = RequireName(name);
        CategoryId = RequireCategory(categoryId);
        Barcode = barcode;
        MinStockLevel = RequireMinStock(minStockLevel);
        Touch(nowUtc, userId);
    }

    public void ChangePricing(Money unitPrice, Money unitCost, DateTime nowUtc, Guid? userId)
    {
        EnsureNotDeleted();
        UnitPrice = unitPrice;
        UnitCost = unitCost;
        Touch(nowUtc, userId);
    }

    public void Deactivate(DateTime nowUtc, Guid? userId)
    {
        EnsureNotDeleted();
        if (!IsActive) throw new DomainException("PRODUCT_ALREADY_INACTIVE", "Product is already inactive.");
        IsActive = false;
        Touch(nowUtc, userId);
    }

    public void Activate(DateTime nowUtc, Guid? userId)
    {
        EnsureNotDeleted();
        if (IsActive) throw new DomainException("PRODUCT_ALREADY_ACTIVE", "Product is already active.");
        IsActive = true;
        Touch(nowUtc, userId);
    }

    /// <summary>"Cannot delete while stock remains" needs StockItems, which this aggregate cannot see: the handler checks it first.</summary>
    public void MarkDeleted(DateTime nowUtc, Guid? userId)
    {
        EnsureNotDeleted();
        IsDeleted = true;
        IsActive = false;
        Touch(nowUtc, userId);
    }

    public void EnsureTracksBatches()
    {
        if (!TracksBatches)
            throw new DomainException("PRODUCT_NOT_BATCH_TRACKED", "This product does not track batches.");
    }

    public void EnsureTracksSerials()
    {
        if (!TracksSerials)
            throw new DomainException("PRODUCT_NOT_SERIAL_TRACKED", "This product does not track serial numbers.");
    }

    /// <summary>
    /// Design 7.4: a batch- or serial-tracked product must name the batch or serial on every physical movement.
    /// The opposite also holds: a plain product cannot be given one, or the ledger would carry meaningless references.
    /// A serial moves one unit at a time, so the quantity of a serial line is exactly 1 (in either direction).
    /// </summary>
    public void EnsureTrackingReferences(Guid? batchId, Guid? serialNumberId, int quantity)
    {
        if (TracksBatches && batchId is null) throw new DomainException("BATCH_REQUIRED", "This product tracks batches: a batch is required.");
        if (!TracksBatches && batchId is not null) throw new DomainException("BATCH_NOT_TRACKED", "This product does not track batches.");
        if (TracksSerials && serialNumberId is null) throw new DomainException("SERIAL_REQUIRED", "This product tracks serial numbers: a serial number is required.");
        if (!TracksSerials && serialNumberId is not null) throw new DomainException("SERIAL_NOT_TRACKED", "This product does not track serial numbers.");
        if (TracksSerials && Math.Abs(quantity) != 1)
            throw new DomainException("SERIAL_QUANTITY_INVALID", "A serial-numbered unit is moved one at a time: the quantity must be 1.");
    }

    private void Touch(DateTime nowUtc, Guid? userId)
    {
        ModifiedAtUtc = nowUtc;
        ModifiedByUserId = userId;
    }

    private void EnsureNotDeleted()
    {
        if (IsDeleted) throw new DomainException("PRODUCT_DELETED", "Product has been deleted.");
    }

    private static string RequireName(string? name)
    {
        var value = name?.Trim();
        if (string.IsNullOrEmpty(value)) throw new DomainException("PRODUCT_NAME_INVALID", "Product name is required.");
        if (value.Length > NameMaxLength) throw new DomainException("PRODUCT_NAME_INVALID", $"Product name must be at most {NameMaxLength} characters.");
        return value;
    }

    private static int RequireCategory(int categoryId) =>
        categoryId > 0 ? categoryId : throw new DomainException("CATEGORY_REQUIRED", "A product must belong to a category.");

    private static int RequireMinStock(int minStockLevel) =>
        minStockLevel >= 0 ? minStockLevel : throw new DomainException("MIN_STOCK_INVALID", "Minimum stock level cannot be negative.");
}
