using FluentAssertions;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Services;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;
using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Models;
using Nexora.Application.UnitTests.Identity;          // FakeClock and FakeCurrentUser, written in Week 2

namespace Nexora.Application.UnitTests.Inventory;

// A fake DATABASE, not a bag of mocks. The stock rules are about what is COMMITTED: a request that fails on line 3 must leave
// lines 1 and 2 unsaved; two requests that load the same row cannot both save it. A stateful fake shows those outcomes directly.

internal sealed class FakeInventoryDb : IInventoryUnitOfWork, IDiscardableUnitOfWork
{
    internal sealed record StockRow(int OnHand, int Reserved, int Version);
    internal sealed record Loaded(StockItem Item, int OnHand, int Reserved, int? Version);   // Version null = a row created in this unit of work

    // ── committed state (what a second connection would see) ──
    public List<Warehouse> Warehouses { get; } = [];
    public List<Category> Categories { get; } = [];
    public List<Product> Products { get; } = [];
    public List<Batch> Batches { get; } = [];
    public List<SerialNumber> Serials { get; } = [];
    public List<StockMovement> Movements { get; } = [];
    public List<StockAdjustment> Adjustments { get; } = [];
    public List<StockTransfer> Transfers { get; } = [];
    public Dictionary<(Guid Product, Guid Warehouse), StockRow> Rows { get; } = [];

    // ── pending state of the current unit of work ──
    internal readonly List<Category> PendingCategories = [];
    internal readonly List<Product> PendingProducts = [];
    internal readonly List<Batch> PendingBatches = [];
    internal readonly List<SerialNumber> PendingSerials = [];
    internal readonly List<StockMovement> PendingMovements = [];
    internal readonly List<StockAdjustment> PendingAdjustments = [];
    internal readonly List<StockTransfer> PendingTransfers = [];
    internal readonly Dictionary<(Guid, Guid), Loaded> Tracked = [];
    internal readonly List<Category> RemovedCategories = [];

    private int _nextCategoryId = 1;

    public int SaveCount { get; private set; }
    public int DiscardCount { get; private set; }

    /// <summary>Runs once, inside the next SaveChanges and before the conflict check: "someone else committed in the meantime".</summary>
    public Action? RivalCommitOnNextSave { get; set; }

    internal void Load(StockItem item, int onHand, int reserved, int? version) => Tracked[(item.ProductId, item.WarehouseId)] = new Loaded(item, onHand, reserved, version);

    public int OnHand(Guid productId, Guid warehouseId) => Rows.TryGetValue((productId, warehouseId), out var r) ? r.OnHand : 0;
    public int Reserved(Guid productId, Guid warehouseId) => Rows.TryGetValue((productId, warehouseId), out var r) ? r.Reserved : 0;

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (RivalCommitOnNextSave is { } rival)
        {
            RivalCommitOnNextSave = null;
            rival();
        }

        // The checks the real database makes: a RowVersion that moved, and a unique key that now exists.
        foreach (var (key, loaded) in Tracked)
        {
            var changed = loaded.Item.QuantityOnHand != loaded.OnHand || loaded.Item.QuantityReserved != loaded.Reserved;
            if (loaded.Version is null)
            {
                if (Rows.ContainsKey(key)) throw new ConflictException("UNIQUE_VIOLATION", "A record with the same unique value already exists.");
            }
            else if (changed && Rows[key].Version != loaded.Version)
            {
                throw new ConcurrencyConflictException(new Exception("row version mismatch"));
            }
        }

        foreach (var (key, loaded) in Tracked)
        {
            var changed = loaded.Item.QuantityOnHand != loaded.OnHand || loaded.Item.QuantityReserved != loaded.Reserved;
            if (loaded.Version is null) Rows[key] = new StockRow(loaded.Item.QuantityOnHand, loaded.Item.QuantityReserved, 1);
            else if (changed) Rows[key] = new StockRow(loaded.Item.QuantityOnHand, loaded.Item.QuantityReserved, Rows[key].Version + 1);
        }

        foreach (var category in PendingCategories) { typeof(Category).BaseType!.GetProperty("Id")!.SetValue(category, _nextCategoryId++); Categories.Add(category); }
        foreach (var removed in RemovedCategories) Categories.Remove(removed);
        Products.AddRange(PendingProducts);
        Batches.AddRange(PendingBatches);
        Serials.AddRange(PendingSerials);
        Movements.AddRange(PendingMovements);
        Adjustments.AddRange(PendingAdjustments);
        Transfers.AddRange(PendingTransfers);

        SaveCount++;
        ClearPending();
        return Task.FromResult(1);
    }

    public void DiscardChanges()
    {
        DiscardCount++;
        ClearPending();
    }

    private void ClearPending()
    {
        PendingCategories.Clear(); PendingProducts.Clear(); PendingBatches.Clear(); PendingSerials.Clear();
        PendingMovements.Clear(); PendingAdjustments.Clear(); PendingTransfers.Clear();
        RemovedCategories.Clear(); Tracked.Clear();
    }

    /// <summary>Another connection commits a change to a stock row (used with <see cref="RivalCommitOnNextSave"/>).</summary>
    public void RivalSetsStock(Guid productId, Guid warehouseId, int onHand, int reserved = 0)
    {
        var version = Rows.TryGetValue((productId, warehouseId), out var r) ? r.Version + 1 : 1;
        Rows[(productId, warehouseId)] = new StockRow(onHand, reserved, version);
    }
}

internal sealed class FakeWarehouses(FakeInventoryDb db) : IWarehouseRepository
{
    public Task<bool> CodeExistsAsync(WarehouseCode code, CancellationToken ct) => Task.FromResult(db.Warehouses.Any(w => w.Code == code));
    public Task<Warehouse?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(db.Warehouses.FirstOrDefault(w => w.Id == id));
    public void Add(Warehouse warehouse) => db.Warehouses.Add(warehouse);
}

internal sealed class FakeCategories(FakeInventoryDb db) : ICategoryRepository
{
    private IEnumerable<Category> All => db.Categories.Concat(db.PendingCategories);

    public Task<Category?> GetByIdAsync(int id, CancellationToken ct) => Task.FromResult(db.Categories.FirstOrDefault(c => c.Id == id));
    public Task<bool> ExistsAsync(int id, CancellationToken ct) => Task.FromResult(db.Categories.Any(c => c.Id == id));
    public Task<bool> NameExistsAsync(string name, int? exceptId, CancellationToken ct) =>
        Task.FromResult(db.Categories.Any(c => c.Id != exceptId && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)));
    public Task<IReadOnlyDictionary<int, int?>> GetParentMapAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<int, int?>>(db.Categories.ToDictionary(c => c.Id, c => c.ParentCategoryId));
    public Task<bool> HasChildrenAsync(int id, CancellationToken ct) => Task.FromResult(db.Categories.Any(c => c.ParentCategoryId == id));
    public Task<bool> HasProductsAsync(int id, CancellationToken ct) => Task.FromResult(db.Products.Any(p => p.CategoryId == id));
    public void Add(Category category) => db.PendingCategories.Add(category);
    public void Remove(Category category) => db.RemovedCategories.Add(category);
}

internal sealed class FakeProducts(FakeInventoryDb db) : IProductRepository
{
    public Task<Product?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(db.Products.FirstOrDefault(p => p.Id == id && !p.IsDeleted));
    public Task<bool> SkuExistsAsync(Sku sku, CancellationToken ct) => Task.FromResult(db.Products.Any(p => !p.IsDeleted && p.Sku == sku));
    public Task<bool> BarcodeExistsAsync(Barcode barcode, Guid? exceptProductId, CancellationToken ct) =>
        Task.FromResult(db.Products.Any(p => !p.IsDeleted && p.Id != exceptProductId && p.Barcode == barcode));
    public void Add(Product product) => db.PendingProducts.Add(product);
}

internal sealed class FakeBatches(FakeInventoryDb db) : IBatchRepository
{
    public Task<Batch?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(db.Batches.FirstOrDefault(b => b.Id == id));
    public Task<bool> NumberExistsAsync(Guid productId, string batchNumber, CancellationToken ct) =>
        Task.FromResult(db.Batches.Any(b => b.ProductId == productId && b.BatchNumber == batchNumber));
    public void Add(Batch batch) => db.PendingBatches.Add(batch);
}

internal sealed class FakeSerials(FakeInventoryDb db) : ISerialNumberRepository
{
    public Task<SerialNumber?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(db.Serials.FirstOrDefault(s => s.Id == id));
    public Task<IReadOnlyList<string>> GetExistingValuesAsync(Guid productId, IReadOnlyCollection<string> values, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(db.Serials.Where(s => s.ProductId == productId && values.Contains(s.SerialValue)).Select(s => s.SerialValue).ToList());
    public void AddRange(IEnumerable<SerialNumber> serials) => db.PendingSerials.AddRange(serials);
}

internal sealed class FakeStockItems(FakeInventoryDb db) : IStockItemRepository
{
    public Task<StockItem?> GetAsync(Guid productId, Guid warehouseId, CancellationToken ct)
    {
        if (db.Tracked.TryGetValue((productId, warehouseId), out var tracked)) return Task.FromResult<StockItem?>(tracked.Item);   // also rows created and not yet saved
        if (!db.Rows.TryGetValue((productId, warehouseId), out var row)) return Task.FromResult<StockItem?>(null);

        // A fresh copy per unit of work: changing it must not change the "database" until SaveChanges.
        var item = StockItem.Create(productId, warehouseId);
        if (row.OnHand > 0) item.Add(Quantity.Create(row.OnHand));
        if (row.Reserved > 0) item.Reserve(Quantity.Create(row.Reserved));
        item.ClearDomainEvents();
        db.Load(item, row.OnHand, row.Reserved, row.Version);
        return Task.FromResult<StockItem?>(item);
    }

    public Task<bool> ProductHasStockAsync(Guid productId, CancellationToken ct) => Task.FromResult(db.Rows.Any(r => r.Key.Product == productId && r.Value.OnHand > 0));
    public Task<bool> WarehouseHasStockAsync(Guid warehouseId, CancellationToken ct) => Task.FromResult(db.Rows.Any(r => r.Key.Warehouse == warehouseId && r.Value.OnHand > 0));
    public void Add(StockItem item) => db.Load(item, 0, 0, null);
}

internal sealed class FakeMovements(FakeInventoryDb db) : IStockMovementRepository
{
    public void Add(StockMovement movement) => db.PendingMovements.Add(movement);
}

internal sealed class FakeAdjustments(FakeInventoryDb db) : IStockAdjustmentRepository
{
    public void Add(StockAdjustment adjustment) => db.PendingAdjustments.Add(adjustment);
}

internal sealed class FakeTransfers(FakeInventoryDb db) : IStockTransferRepository
{
    public void Add(StockTransfer transfer) => db.PendingTransfers.Add(transfer);
}

internal sealed class FakeLedger(FakeInventoryDb db) : IStockLedgerQueries
{
    public Task<int> GetBalanceAsync(Guid productId, Guid? warehouseId, Guid? batchId, Guid? serialNumberId, CancellationToken ct) =>
        Task.FromResult(db.Movements
            .Where(m => m.MovementType.ChangesOnHand() && m.ProductId == productId)
            .Where(m => warehouseId is null || m.WarehouseId == warehouseId)
            .Where(m => batchId is null || m.BatchId == batchId)
            .Where(m => serialNumberId is null || m.SerialNumberId == serialNumberId)
            .Sum(m => m.Quantity));
}

/// <summary>Everything one test needs: the fake database, every port over it, the real StockService, and a few builders.</summary>
internal sealed class InventoryWorld
{
    public static readonly Guid Caller = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public FakeInventoryDb Db { get; } = new();
    public FakeClock Clock { get; } = new(new DateTime(2026, 3, 1, 9, 0, 0, DateTimeKind.Utc));
    public FakeCurrentUser User { get; } = new(Caller);
    public AuditScope Audit { get; } = new();

    public FakeWarehouses Warehouses { get; }
    public FakeCategories Categories { get; }
    public FakeProducts Products { get; }
    public FakeBatches Batches { get; }
    public FakeSerials Serials { get; }
    public FakeStockItems StockItems { get; }
    public FakeMovements Movements { get; }
    public FakeAdjustments Adjustments { get; }
    public FakeTransfers Transfers { get; }
    public FakeLedger Ledger { get; }
    public StockService Stock { get; }

    public InventoryWorld()
    {
        Warehouses = new(Db); Categories = new(Db); Products = new(Db); Batches = new(Db); Serials = new(Db);
        StockItems = new(Db); Movements = new(Db); Adjustments = new(Db); Transfers = new(Db); Ledger = new(Db);
        Stock = new StockService(Products, Batches, Serials, StockItems, Movements, Ledger, Clock);
    }

    // ── builders: put data straight into the committed state ──
    public Warehouse AddWarehouse(string code = "WH-01", bool active = true)
    {
        var warehouse = Warehouse.Create(WarehouseCode.Create(code), $"Warehouse {code}", null);
        if (!active) warehouse.Deactivate();
        Db.Warehouses.Add(warehouse);
        return warehouse;
    }

    public Category AddCategory(string name = "General", int? parent = null)
    {
        var category = Category.Create(name, parent);
        typeof(Category).BaseType!.GetProperty("Id")!.SetValue(category, Db.Categories.Count + 100);
        Db.Categories.Add(category);
        return category;
    }

    public Product AddProduct(string sku = "SKU-1", bool batches = false, bool serials = false, int minStock = 0, int? categoryId = null, string? barcode = null)
    {
        var product = Product.Create(Sku.Create(sku), $"Product {sku}", categoryId ?? AddCategory($"Cat for {sku}").Id, Barcode.CreateOptional(barcode),
            Money.Create(10m), Money.Create(6m), minStock, batches, serials, Clock.Now, Caller);
        Db.Products.Add(product);
        return product;
    }

    public Batch AddBatch(Product product, string number = "B-1")
    {
        var batch = Batch.Create(product.Id, number, new DateOnly(2026, 2, 1), null);
        Db.Batches.Add(batch);
        return batch;
    }

    public SerialNumber AddSerial(Product product, string value)
    {
        var serial = SerialNumber.Create(product.Id, value);
        Db.Serials.Add(serial);
        return serial;
    }

    /// <summary>Stock that is already on the shelf: a StockItem row AND the ledger movement that explains it (so the two agree).</summary>
    public void Shelve(Product product, Warehouse warehouse, int quantity, Guid? batchId = null, Guid? serialId = null)
    {
        var key = (product.Id, warehouse.Id);
        var before = Db.Rows.TryGetValue(key, out var row) ? row : new FakeInventoryDb.StockRow(0, 0, 0);
        Db.Rows[key] = before with { OnHand = before.OnHand + quantity, Version = before.Version + 1 };
        Db.Movements.Add(StockMovement.Create(MovementType.Adjustment, product.Id, warehouse.Id, quantity, batchId, serialId, "Seed", Guid.NewGuid(), Clock.Now));
    }

    /// <summary>The invariant of design 7.4: the cached balance equals the sum of the ledger, for every product and warehouse.</summary>
    public void AssertLedgerMatchesBalances()
    {
        foreach (var ((productId, warehouseId), row) in Db.Rows)
        {
            var ledger = Db.Movements.Where(m => m.ProductId == productId && m.WarehouseId == warehouseId && m.MovementType.ChangesOnHand()).Sum(m => m.Quantity);
            ledger.Should().Be(row.OnHand, $"the ledger and the StockItem must agree for {productId}/{warehouseId}");

            var reserved = Db.Movements.Where(m => m.ProductId == productId && m.WarehouseId == warehouseId
                && (m.MovementType == MovementType.Reservation || m.MovementType == MovementType.ReservationRelease)).Sum(m => m.Quantity);
            reserved.Should().Be(row.Reserved, "reservation movements must add up to the reserved quantity");
        }
    }
}
