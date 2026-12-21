using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Application.UnitTests.Identity;           // FakeClock and FakeCurrentUser, written in Week 2
using Nexora.Domain.Inventory;
using Nexora.Domain.Purchasing;

namespace Nexora.Application.UnitTests.Purchasing;

/// <summary>Committed state plus a save counter. Removal is applied at SaveChanges, like EF: a handler that fails before saving removes nothing.</summary>
internal sealed class FakePurchasingDb : IPurchasingUnitOfWork
{
    public List<Supplier> Suppliers { get; } = [];
    public List<PurchaseRequest> Requests { get; } = [];
    public List<PurchaseOrder> Orders { get; } = [];
    public List<GoodsReceipt> Receipts { get; } = [];
    public List<SupplierInvoice> Invoices { get; } = [];
    internal readonly List<PurchaseOrder> PendingOrders = [];
    internal readonly List<GoodsReceipt> PendingReceipts = [];
    internal readonly List<SupplierInvoice> PendingInvoices = [];
    internal readonly List<Supplier> PendingSuppliers = [];
    internal readonly List<PurchaseRequest> PendingRequests = [];
    internal readonly List<PurchaseRequest> PendingRemovals = [];

    public int SaveCount { get; private set; }
    public bool ConflictOnNextSave { get; set; }

    /// <summary>Week 5: a database that fails the way a real one can, AFTER the other module has already saved (see FakeCrossModuleTransaction).</summary>
    public Exception? FailNextSaveWith { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (ConflictOnNextSave)
        {
            ConflictOnNextSave = false;
            throw new ConcurrencyConflictException(new Exception("row version mismatch"));
        }

        if (FailNextSaveWith is { } failure)
        {
            FailNextSaveWith = null;
            throw failure;
        }

        Suppliers.AddRange(PendingSuppliers); PendingSuppliers.Clear();
        Requests.AddRange(PendingRequests); PendingRequests.Clear();
        Orders.AddRange(PendingOrders); PendingOrders.Clear();
        Receipts.AddRange(PendingReceipts); PendingReceipts.Clear();
        Invoices.AddRange(PendingInvoices); PendingInvoices.Clear();
        foreach (var r in PendingRemovals) Requests.Remove(r);
        PendingRemovals.Clear();
        SaveCount++;
        return Task.FromResult(1);
    }

    public bool HasPendingChanges =>
        PendingSuppliers.Count + PendingRequests.Count + PendingRemovals.Count + PendingOrders.Count + PendingReceipts.Count + PendingInvoices.Count > 0;

    /// <summary>A real context drops its tracked changes when the transaction rolls back. This is that: pending rows vanish.</summary>
    public void DiscardPending()
    {
        PendingSuppliers.Clear(); PendingRequests.Clear(); PendingRemovals.Clear();
        PendingOrders.Clear(); PendingReceipts.Clear(); PendingInvoices.Clear();
    }

    /// <summary>What a ROLLBACK does to rows that were already saved inside the transaction: they are gone again.</summary>
    public Action TakeSnapshot()
    {
        var (suppliers, requests, orders, receipts, invoices, saves) =
            (Suppliers.ToList(), Requests.ToList(), Orders.ToList(), Receipts.ToList(), Invoices.ToList(), SaveCount);
        return () =>
        {
            Suppliers.Clear(); Suppliers.AddRange(suppliers);
            Requests.Clear(); Requests.AddRange(requests);
            Orders.Clear(); Orders.AddRange(orders);
            Receipts.Clear(); Receipts.AddRange(receipts);
            Invoices.Clear(); Invoices.AddRange(invoices);
            SaveCount = saves;
        };
    }
}

internal sealed class FakeSuppliers(FakePurchasingDb db) : ISupplierRepository
{
    public Task<Supplier?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(db.Suppliers.Concat(db.PendingSuppliers).FirstOrDefault(s => s.Id == id && !s.IsDeleted));      // the global query filter
    public void Add(Supplier supplier) => db.PendingSuppliers.Add(supplier);
}

internal sealed class FakeRequests(FakePurchasingDb db) : IPurchaseRequestRepository
{
    public Task<PurchaseRequest?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(db.Requests.Concat(db.PendingRequests).FirstOrDefault(r => r.Id == id));
    public void Add(PurchaseRequest request) => db.PendingRequests.Add(request);
    public void Remove(PurchaseRequest request) => db.PendingRemovals.Add(request);
}

internal sealed class FakeNumbers : IPurchaseRequestNumberGenerator
{
    private int _next;
    public Task<string> NextAsync(CancellationToken ct) => Task.FromResult($"PR-{++_next:D6}");
}

internal sealed class FakeProductLookup : IProductLookup
{
    public Dictionary<Guid, ProductReference> Products { get; } = [];
    public int Calls { get; private set; }

    public ProductReference Add(string sku, bool active = true)
    {
        var p = new ProductReference(Guid.NewGuid(), sku, $"Name of {sku}", active);
        Products[p.Id] = p;
        return p;
    }

    public Task<IReadOnlyDictionary<Guid, ProductReference>> GetAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult<IReadOnlyDictionary<Guid, ProductReference>>(ids.Where(Products.ContainsKey).ToDictionary(i => i, i => Products[i]));
    }
}

internal sealed class FakeRequestQueries(FakePurchasingDb db) : IPurchaseRequestQueries
{
    public Task<PurchaseRequestDto?> GetByIdAsync(Guid id, Guid viewerUserId, CancellationToken ct)
    {
        var r = db.Requests.FirstOrDefault(x => x.Id == id && (x.Status != PurchaseRequestStatus.Draft || x.RequestedByUserId == viewerUserId));
        return Task.FromResult(r is null ? null : PurchaseRequestDto.From(r));
    }

    public Task<PagedList<PurchaseRequestSummaryDto>> ListAsync(PageQuery page, PurchaseRequestStatus? status, bool mine, Guid viewerUserId, CancellationToken ct) =>
        throw new NotSupportedException("The list filter is SQL; the integration tests cover it.");
}

// ───────────────────────────────────────────── Week 5 ─────────────────────────────────────────────
internal sealed class FakePurchaseOrders(FakePurchasingDb db) : IPurchaseOrderRepository
{
    public Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(db.Orders.Concat(db.PendingOrders).FirstOrDefault(o => o.Id == id));
    public Task<bool> ExistsForRequestAsync(Guid purchaseRequestId, CancellationToken ct) =>
        Task.FromResult(db.Orders.Concat(db.PendingOrders).Any(o => o.PurchaseRequestId == purchaseRequestId));
    public Task<bool> SupplierHasOpenOrdersAsync(Guid supplierId, CancellationToken ct) =>
        Task.FromResult(db.Orders.Any(o => o.SupplierId == supplierId && o.Status is PurchaseOrderStatus.Issued or PurchaseOrderStatus.PartiallyReceived));
    public void Add(PurchaseOrder order) => db.PendingOrders.Add(order);
}

internal sealed class FakeReceipts(FakePurchasingDb db) : IGoodsReceiptRepository
{
    public void Add(GoodsReceipt receipt) => db.PendingReceipts.Add(receipt);
}

internal sealed class FakeInvoices(FakePurchasingDb db) : ISupplierInvoiceRepository
{
    public Task<SupplierInvoice?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(db.Invoices.Concat(db.PendingInvoices).FirstOrDefault(i => i.Id == id));
    public Task<bool> ExistsAsync(Guid supplierId, string invoiceNumber, CancellationToken ct) =>
        Task.FromResult(db.Invoices.Concat(db.PendingInvoices).Any(i => i.SupplierId == supplierId
            && string.Equals(i.InvoiceNumber, invoiceNumber, StringComparison.OrdinalIgnoreCase)));       // the SQL Server collation ignores case
    public void Add(SupplierInvoice invoice) => db.PendingInvoices.Add(invoice);
}

internal sealed class FakeDocumentNumbers : IPurchasingDocumentNumbers
{
    private int _po, _gr;
    public int GoodsReceiptCalls => _gr;
    public Task<string> NextPurchaseOrderAsync(CancellationToken ct) => Task.FromResult($"PO-{++_po:D6}");
    public Task<string> NextGoodsReceiptAsync(CancellationToken ct) => Task.FromResult($"GR-{++_gr:D6}");
}

internal sealed class FakeWarehouseLookup : IWarehouseLookup
{
    public Dictionary<Guid, WarehouseReference> Warehouses { get; } = [];

    public WarehouseReference Add(string code, bool active = true)
    {
        var w = new WarehouseReference(Guid.NewGuid(), code, $"Warehouse {code}", active);
        Warehouses[w.Id] = w;
        return w;
    }

    public Task<WarehouseReference?> GetAsync(Guid warehouseId, CancellationToken ct) =>
        Task.FromResult(Warehouses.TryGetValue(warehouseId, out var w) ? w : null);
}

/// <summary>
/// Inventory's side of a receipt. Like the real StockService it only changes TRACKED state: movements wait in <see cref="Pending"/> until
/// the transaction saves this "context", and are thrown away if it rolls back.
/// </summary>
internal sealed class FakeStockService : IStockService
{
    public List<StockMovementRequest> Committed { get; } = [];
    internal readonly List<StockMovementRequest> Pending = [];

    /// <summary>Return an exception to make the call for that movement fail (a missing batch, a product that requires serial numbers...).</summary>
    public Func<StockMovementRequest, Exception?>? FailWhen { get; set; }
    public Exception? FailNextSaveWith { get; set; }
    public int SaveCount { get; private set; }

    public Task ReceiveAsync(StockMovementRequest request, CancellationToken ct)
    {
        if (FailWhen?.Invoke(request) is { } failure) throw failure;
        Pending.Add(request);
        return Task.CompletedTask;
    }

    public Task AdjustAsync(StockMovementRequest request, CancellationToken ct) => throw new NotSupportedException();
    public Task TransferAsync(Guid transferId, Guid fromWarehouseId, Guid toWarehouseId, TransferLineInput line, CancellationToken ct) => throw new NotSupportedException();

    public bool HasPendingChanges => Pending.Count > 0;

    public Task SaveAsync()
    {
        if (FailNextSaveWith is { } failure)
        {
            FailNextSaveWith = null;
            throw failure;
        }

        Committed.AddRange(Pending);
        Pending.Clear();
        SaveCount++;
        return Task.CompletedTask;
    }

    public void DiscardPending() => Pending.Clear();

    public Action TakeSnapshot()
    {
        var (committed, saves) = (Committed.ToList(), SaveCount);
        return () => { Committed.Clear(); Committed.AddRange(committed); SaveCount = saves; };
    }
}

/// <summary>
/// The Infrastructure port, in memory, with the contract the real one promises: run the work, save Purchasing then Inventory, commit.
/// If anything throws, EVERYTHING goes back, including what the first save already wrote. That "including" is what the atomicity tests are about.
/// </summary>
internal sealed class FakeCrossModuleTransaction(FakePurchasingDb purchasing, FakeStockService inventory) : ICrossModuleTransaction
{
    public int Runs { get; private set; }
    public int Commits { get; private set; }
    public int Rollbacks { get; private set; }

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        Runs++;
        var restorePurchasing = purchasing.TakeSnapshot();
        var restoreInventory = inventory.TakeSnapshot();
        try
        {
            var result = await work(cancellationToken);

            if (purchasing.HasPendingChanges) await purchasing.SaveChangesAsync(cancellationToken);     // fixed order: Purchasing,
            if (inventory.HasPendingChanges) await inventory.SaveAsync();                               // then Inventory

            Commits++;
            return result;
        }
        catch
        {
            restorePurchasing();
            restoreInventory();
            purchasing.DiscardPending();
            inventory.DiscardPending();
            Rollbacks++;
            throw;
        }
    }
}

internal sealed class FakeOrderQueries(FakePurchasingDb db) : IPurchaseOrderQueries
{
    public Task<PurchaseOrderDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var o = db.Orders.FirstOrDefault(x => x.Id == id);
        return Task.FromResult(o is null ? null : PurchaseOrderDto.From(o, db.Suppliers.FirstOrDefault(s => s.Id == o.SupplierId)?.Name));
    }

    public Task<PagedList<PurchaseOrderSummaryDto>> ListAsync(PageQuery page, PurchaseOrderStatus? status, Guid? supplierId, CancellationToken ct) =>
        throw new NotSupportedException("The list filter is SQL; the integration tests cover it.");
}

internal sealed class FakeReceiptQueries(FakePurchasingDb db) : IGoodsReceiptQueries
{
    public Task<GoodsReceiptDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var r = db.Receipts.FirstOrDefault(x => x.Id == id);
        return Task.FromResult(r is null ? null : GoodsReceiptDto.From(r, db.Orders.Single(o => o.Id == r.PurchaseOrderId)));
    }

    public Task<PagedList<GoodsReceiptSummaryDto>> ListAsync(PageQuery page, Guid? purchaseOrderId, CancellationToken ct) =>
        throw new NotSupportedException("The list filter is SQL; the integration tests cover it.");
}

internal sealed class FakeInvoiceQueries(FakePurchasingDb db) : ISupplierInvoiceQueries
{
    public Task<SupplierInvoiceDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var i = db.Invoices.FirstOrDefault(x => x.Id == id);
        return Task.FromResult(i is null ? null : SupplierInvoiceDto.From(i, db.Orders.FirstOrDefault(o => o.Id == i.PurchaseOrderId)?.PoNumber));
    }

    public Task<PagedList<SupplierInvoiceSummaryDto>> ListAsync(PageQuery page, SupplierInvoiceStatus? status, Guid? supplierId, Guid? purchaseOrderId, CancellationToken ct) =>
        throw new NotSupportedException("The list filter is SQL; the integration tests cover it.");
}

/// <summary>Everything a Purchasing handler needs, wired once per test. The caller is whoever the test says it is.</summary>
internal sealed class PurchasingWorld
{
    public FakePurchasingDb Db { get; } = new();
    public FakeSuppliers Suppliers { get; }
    public FakeRequests Requests { get; }
    public FakeNumbers Numbers { get; } = new();
    public FakeProductLookup Products { get; } = new();
    public FakePurchaseOrders Orders { get; }
    public FakeReceipts Receipts { get; }
    public FakeInvoices Invoices { get; }
    public FakeDocumentNumbers DocumentNumbers { get; } = new();
    public FakeWarehouseLookup Warehouses { get; } = new();
    public FakeStockService Stock { get; } = new();
    public FakeCrossModuleTransaction Transaction { get; }
    public AuditScope Audit { get; } = new();
    public FakeClock Clock { get; } = new(new DateTime(2026, 11, 6, 9, 0, 0, DateTimeKind.Utc));
    public Guid Requester { get; } = Guid.NewGuid();
    public Guid Manager { get; } = Guid.NewGuid();
    public Guid Clerk { get; } = Guid.NewGuid();
    public Guid Receiver { get; } = Guid.NewGuid();

    public PurchasingWorld()
    {
        Suppliers = new(Db);
        Requests = new(Db);
        Orders = new(Db);
        Receipts = new(Db);
        Invoices = new(Db);
        Transaction = new(Db, Stock);
        Audit.Begin("PurchaseRequest.Test");           // the AuditBehavior does this for a real [Auditable] command
    }

    public FakeCurrentUser As(Guid? userId) => new(userId);

    /// <summary>A request that already exists in the database, in the given state, owned by <see cref="Requester"/>.</summary>
    public PurchaseRequest Existing(PurchaseRequestStatus status = PurchaseRequestStatus.PendingApproval, Guid? owner = null)
    {
        var product = Products.Add($"SKU-{Products.Products.Count + 1}");
        var pr = PurchaseRequest.CreateDraft($"PR-9{Db.Requests.Count:D5}", owner ?? Requester, Clock.Now, [new(product.Id, 5, 2m)]);
        if (status != PurchaseRequestStatus.Draft) pr.Submit(Clock.Now);
        if (status == PurchaseRequestStatus.Approved) pr.Approve(Manager, Clock.Now);
        if (status == PurchaseRequestStatus.Rejected) pr.Reject(Manager, "no", Clock.Now);
        pr.ClearDomainEvents();
        Db.Requests.Add(pr);
        return pr;
    }

    // ── Week 5 ──
    public Supplier ExistingSupplier(string name = "Acme Trading", bool active = true)
    {
        var s = Supplier.Create(name, "sales@acme.test", null, Clock.Now, Manager);
        if (!active) s.Deactivate();
        Db.Suppliers.Add(s);
        return s;
    }

    /// <summary>An Issued order for an approved request (5 units of one product at 2.00), already saved. Optionally with over-receipt allowed on its line.</summary>
    public PurchaseOrder ExistingOrder(Supplier? supplier = null, bool allowOverReceipt = false)
    {
        var request = Existing(PurchaseRequestStatus.Approved);
        PurchaseOrderLineTerms[] terms = allowOverReceipt ? [new PurchaseOrderLineTerms(request.Lines[0].ProductId, null, AllowOverReceipt: true)] : [];
        var order = PurchaseOrder.Issue($"PO-9{Db.Orders.Count:D5}", request, supplier ?? ExistingSupplier(), Clerk, Clock.Now, null, terms);
        order.ClearDomainEvents();
        Db.Orders.Add(order);
        return order;
    }

    public WarehouseReference ExistingWarehouse(string code = "MAIN", bool active = true) => Warehouses.Add(code, active);

    /// <summary>An order that has already received <paramref name="quantity"/> units on its only line.</summary>
    public PurchaseOrder ExistingOrderReceived(int quantity)
    {
        var order = ExistingOrder();
        order.Receive("GR-900001", ExistingWarehouse("OLD").Id, Clerk, Clock.Now, [new GoodsReceiptLineInput(order.Lines[0].Id, quantity)]);
        order.ClearDomainEvents();
        return order;
    }

    /// <summary>An invoice that is already recorded against an order that has received goods.</summary>
    public SupplierInvoice ExistingInvoice(string number = "INV-1")
    {
        var order = ExistingOrderReceived(5);
        var invoice = SupplierInvoice.Record(order, number, new DateOnly(2026, 11, 6), new DateOnly(2026, 12, 6), 1m, 11m,
            [new SupplierInvoiceLineInput(order.Lines[0].ProductId, "Parts", 5, 2m, 10m)], Clerk, Clock.Now);
        invoice.ClearDomainEvents();
        Db.Invoices.Add(invoice);
        return invoice;
    }
}
