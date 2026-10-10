using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Warehouses;
using Nexora.Domain.Inventory;

namespace Nexora.Infrastructure.Persistence.Inventory.Queries;

internal sealed class WarehouseQueries(InventoryDbContext db) : IWarehouseQueries
{
    public async Task<WarehouseDto?> GetByIdAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Warehouses.AsNoTracking()
            .Where(w => w.Id == id)
            .Select(w => new { w.Id, w.Code, w.Name, w.Address, w.IsActive })
            .FirstOrDefaultAsync(ct);

        return row is null ? null : new WarehouseDto(row.Id, row.Code.Value, row.Name, row.Address, row.IsActive);
    }

    public async Task<PagedList<WarehouseDto>> ListAsync(PageQuery page, bool? isActive, CancellationToken ct)
    {
        var query = db.Warehouses.AsNoTracking().AsQueryable();

        if (isActive is not null)
            query = query.Where(w => w.IsActive == isActive.Value);

        if (!string.IsNullOrWhiteSpace(page.Search))
        {
            var term = page.Search.Trim();
            query = query.Where(w => w.Name.Contains(term));
        }

        var total = await query.CountAsync(ct);

        var descending = page.Sort?.StartsWith('-') == true;
        IOrderedQueryable<Warehouse> ordered = page.Sort?.TrimStart('-').ToLowerInvariant() switch
        {
            "code" => descending ? query.OrderByDescending(w => w.Code) : query.OrderBy(w => w.Code),
            _      => descending ? query.OrderByDescending(w => w.Name) : query.OrderBy(w => w.Name)
        };

        var rows = await ordered.ThenBy(w => w.Id)                 // stable order → stable pages
            .Skip(page.Skip).Take(page.SafePageSize)
            .Select(w => new { w.Id, w.Code, w.Name, w.Address, w.IsActive })
            .ToListAsync(ct);

        var items = rows.Select(r => new WarehouseDto(r.Id, r.Code.Value, r.Name, r.Address, r.IsActive)).ToList();
        return new PagedList<WarehouseDto>(items, page.SafePage, page.SafePageSize, total);
    }
}
