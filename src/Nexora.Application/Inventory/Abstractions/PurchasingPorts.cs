using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Models;
using Nexora.Domain.Purchasing;

namespace Nexora.Application.Purchasing.Abstractions;

/// <summary>Commits what a Purchasing handler changed, in one transaction (the PurchasingDbContext).</summary>
public interface IPurchasingUnitOfWork : IUnitOfWork { }

public interface ISupplierRepository
{
    /// <summary>Tracked. Soft-deleted suppliers are invisible (global query filter).</summary>
    Task<Supplier?> GetByIdAsync(Guid id, CancellationToken ct);
    void Add(Supplier supplier);
}

public interface IPurchaseRequestRepository
{
    /// <summary>Tracked, with its lines.</summary>
    Task<PurchaseRequest?> GetByIdAsync(Guid id, CancellationToken ct);
    void Add(PurchaseRequest request);
    void Remove(PurchaseRequest request);
}

/// <summary>Schema v2: "RequestNumber is generated from a SQL SEQUENCE". The SEQUENCE is the only thing that can hand out a number twice-safe under concurrency.</summary>
public interface IPurchaseRequestNumberGenerator
{
    Task<string> NextAsync(CancellationToken ct);
}

public interface ISupplierQueries
{
    Task<SupplierDto?> GetByIdAsync(Guid id, CancellationToken ct);
    Task<PagedList<SupplierDto>> ListAsync(PageQuery page, bool? isActive, CancellationToken ct);
}

public interface IPurchaseRequestQueries
{
    /// <summary>Null when it does not exist OR is someone else's draft (🟧 drafts are private to their owner).</summary>
    Task<PurchaseRequestDto?> GetByIdAsync(Guid id, Guid viewerUserId, CancellationToken ct);

    Task<PagedList<PurchaseRequestSummaryDto>> ListAsync(PageQuery page, PurchaseRequestStatus? status, bool mine, Guid viewerUserId, CancellationToken ct);
}
