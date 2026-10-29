using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nexora.Application.Audit;
using Nexora.Application.Common.Models;

namespace Nexora.Infrastructure.Persistence.Platform;

internal sealed class AuditLogQueries(PlatformDbContext db) : IAuditLogQueries
{
    public async Task<PagedList<AuditLogDto>> ListAsync(AuditLogFilter filter, PageQuery page, CancellationToken ct)
    {
        var query = db.AuditLogs.AsNoTracking().AsQueryable();

        if (filter.EntityType is not null) query = query.Where(a => a.EntityType == filter.EntityType);
        if (filter.EntityId is not null)   query = query.Where(a => a.EntityId == filter.EntityId);
        if (filter.UserId is not null)     query = query.Where(a => a.UserId == filter.UserId);
        if (filter.FromUtc is not null)    query = query.Where(a => a.TimestampUtc >= filter.FromUtc);
        if (filter.ToUtc is not null)      query = query.Where(a => a.TimestampUtc <= filter.ToUtc);

        var total = await query.CountAsync(ct);

        var rows = await query.OrderByDescending(a => a.TimestampUtc).ThenByDescending(a => a.Id)   // newest first, stable pages
            .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(ct);

        var items = rows.Select(a => new AuditLogDto(a.Id, a.UserId, a.Action, a.EntityType, a.EntityId,
            Parse(a.OldValues), Parse(a.NewValues), a.IpAddress, a.CorrelationId, a.TimestampUtc)).ToList();

        return new PagedList<AuditLogDto>(items, page.SafePage, page.SafePageSize, total);
    }

    private static JsonElement? Parse(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();                       // Clone: the document is disposed when we leave
    }
}
