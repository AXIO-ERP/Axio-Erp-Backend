using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Models;
using Nexora.Application.Purchasing;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

namespace Nexora.Infrastructure.Persistence.Purchasing.Queries;

internal sealed class SupplierQueries(PurchasingDbContext db) : ISupplierQueries
{
    private static readonly System.Linq.Expressions.Expression<Func<Supplier, SupplierDto>> ToDto =
        s => new SupplierDto(s.Id, s.Name, s.Email, s.Phone, s.PerformanceScore, s.IsActive, s.CreatedAtUtc);

    public Task<SupplierDto?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.Suppliers.AsNoTracking().Where(s => s.Id == id).Select(ToDto).FirstOrDefaultAsync(ct);

    public async Task<PagedList<SupplierDto>> ListAsync(PageQuery page, bool? isActive, CancellationToken ct)
    {
        var query = db.Suppliers.AsNoTracking().AsQueryable();

        if (isActive is { } active) query = query.Where(s => s.IsActive == active);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(s => s.Name.Contains(term) || (s.Email != null && s.Email.Contains(term)));
        }

        var total = await query.CountAsync(ct);

        var ordered = page.Sort switch
        {
            "-name" => query.OrderByDescending(s => s.Name),
            "createdAt" => query.OrderBy(s => s.CreatedAtUtc),
            "-createdAt" => query.OrderByDescending(s => s.CreatedAtUtc),
            _ => query.OrderBy(s => s.Name)
        };

        var items = await ordered.ThenBy(s => s.Id).Skip(page.Skip).Take(page.SafePageSize).Select(ToDto).ToListAsync(ct);
        return new PagedList<SupplierDto>(items, page.SafePage, page.SafePageSize, total);
    }
}

internal sealed class PurchaseRequestQueries(PurchasingDbContext db) : IPurchaseRequestQueries
{
    /// <summary>🟧 A draft is private to its owner. Everything else is visible to everyone who may read purchase requests.</summary>
    private IQueryable<PurchaseRequest> VisibleTo(Guid viewer) =>
        db.PurchaseRequests.AsNoTracking().Where(r => r.Status != PurchaseRequestStatus.Draft || r.RequestedByUserId == viewer);

    public async Task<PurchaseRequestDto?> GetByIdAsync(Guid id, Guid viewerUserId, CancellationToken ct)
    {
        var request = await VisibleTo(viewerUserId).Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id, ct);
        return request is null ? null : PurchaseRequestDto.From(request);
    }

    public async Task<PagedList<PurchaseRequestSummaryDto>> ListAsync(PageQuery page, PurchaseRequestStatus? status, bool mine, Guid viewerUserId, CancellationToken ct)
    {
        var query = VisibleTo(viewerUserId);

        if (status is { } s) query = query.Where(r => r.Status == s);
        if (mine) query = query.Where(r => r.RequestedByUserId == viewerUserId);
        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(r => r.RequestNumber.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var ordered = page.Sort switch
        {
            "createdAt" => query.OrderBy(r => r.CreatedAtUtc),
            "number" => query.OrderBy(r => r.RequestNumber),
            "-number" => query.OrderByDescending(r => r.RequestNumber),
            _ => query.OrderByDescending(r => r.CreatedAtUtc)               // newest first unless asked otherwise
        };

        // The page is small (SafePageSize), so loading its lines to compute the total in the aggregate is cheaper than inventing SQL
        // for "sum of quantity × a value-object cost".
        var rows = await ordered.ThenBy(r => r.Id).Skip(page.Skip).Take(page.SafePageSize).Include(r => r.Lines).ToListAsync(ct);

        var items = rows.Select(r => new PurchaseRequestSummaryDto(r.Id, r.RequestNumber, r.RequestedByUserId, r.Status.ToString(), r.Lines.Count, r.EstimatedTotal, r.CreatedAtUtc)).ToList();
        return new PagedList<PurchaseRequestSummaryDto>(items, page.SafePage, page.SafePageSize, total);
    }
}
