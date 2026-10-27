using System.Text.Json;
using Nexora.Application.Common.Models;

namespace Nexora.Application.Audit;

public sealed record AuditLogDto(
    long Id, Guid? UserId, string Action, string EntityType, string EntityId,
    JsonElement? OldValues, JsonElement? NewValues, string? IpAddress, Guid? CorrelationId, DateTime TimestampUtc);

/// <summary>Filters of GET /audit-logs (design 24.2: by entity, user and date range).</summary>
public sealed record AuditLogFilter(string? EntityType, string? EntityId, Guid? UserId, DateTime? FromUtc, DateTime? ToUtc);

public interface IAuditLogQueries
{
    Task<PagedList<AuditLogDto>> ListAsync(AuditLogFilter filter, PageQuery page, CancellationToken ct);
}
