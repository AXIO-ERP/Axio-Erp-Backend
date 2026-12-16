using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Application.UnitTests.Identity;           // FakeClock and FakeCurrentUser, written in Week 2
using Nexora.Domain.Purchasing;

namespace Nexora.Application.UnitTests.Purchasing;

/// <summary>Committed state plus a save counter. Removal is applied at SaveChanges, like EF: a handler that fails before saving removes nothing.</summary>
internal sealed class FakePurchasingDb : IPurchasingUnitOfWork
{
    public List<Supplier> Suppliers { get; } = [];
    public List<PurchaseRequest> Requests { get; } = [];
    internal readonly List<Supplier> PendingSuppliers = [];
    internal readonly List<PurchaseRequest> PendingRequests = [];
    internal readonly List<PurchaseRequest> PendingRemovals = [];

    public int SaveCount { get; private set; }
    public bool ConflictOnNextSave { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (ConflictOnNextSave)
        {
            ConflictOnNextSave = false;
            throw new ConcurrencyConflictException(new Exception("row version mismatch"));
        }

        Suppliers.AddRange(PendingSuppliers); PendingSuppliers.Clear();
        Requests.AddRange(PendingRequests); PendingRequests.Clear();
        foreach (var r in PendingRemovals) Requests.Remove(r);
        PendingRemovals.Clear();
        SaveCount++;
        return Task.FromResult(1);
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

/// <summary>Everything a Purchasing handler needs, wired once per test. The caller is whoever the test says it is.</summary>
internal sealed class PurchasingWorld
{
    public FakePurchasingDb Db { get; } = new();
    public FakeSuppliers Suppliers { get; }
    public FakeRequests Requests { get; }
    public FakeNumbers Numbers { get; } = new();
    public FakeProductLookup Products { get; } = new();
    public AuditScope Audit { get; } = new();
    public FakeClock Clock { get; } = new(new DateTime(2026, 11, 6, 9, 0, 0, DateTimeKind.Utc));
    public Guid Requester { get; } = Guid.NewGuid();
    public Guid Manager { get; } = Guid.NewGuid();

    public PurchasingWorld()
    {
        Suppliers = new(Db);
        Requests = new(Db);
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
}
