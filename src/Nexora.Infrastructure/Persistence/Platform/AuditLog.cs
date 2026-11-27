namespace Nexora.Infrastructure.Persistence.Platform;

/// <summary>One row of audit.AuditLogs (Schema v2). Append-only: nothing in the code ever updates or deletes a row.</summary>
public sealed class AuditLog
{
    private AuditLog() { }

    public long Id { get; private set; }                         // bigint IDENTITY: sequential inserts at high volume (design 24.2)
    public Guid? CompanyId { get; private set; }                 // reserved for multi-tenancy (A-1)
    public Guid? UserId { get; private set; }
    public string Action { get; private set; } = null!;
    public string EntityType { get; private set; } = null!;
    public string EntityId { get; private set; } = null!;
    public string? OldValues { get; private set; }               // JSON
    public string? NewValues { get; private set; }               // JSON
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public Guid? CorrelationId { get; private set; }
    public DateTime TimestampUtc { get; private set; }

    public static AuditLog Create(Guid? userId, string action, string entityType, string entityId, string? oldValues,
        string? newValues, string? ip, string? userAgent, Guid? correlationId, DateTime nowUtc) => new()
        {
            UserId = userId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            OldValues = oldValues,
            NewValues = newValues,
            IpAddress = ip,
            UserAgent = userAgent is { Length: > 300 } ? userAgent[..300] : userAgent,
            CorrelationId = correlationId,
            TimestampUtc = nowUtc
        };

    /// <summary>Only for rows written before the audited entity's database-generated key existed.</summary>
    internal void CompleteEntityId(string entityId) => EntityId = entityId;

    internal void Complete(string entityId, string? newValues)
    {
        EntityId = entityId;
        NewValues = newValues;

    }

}

/// <summary>Minimal stand-in for identity.Users so the audit table can declare its foreign key without Platform knowing Identity's classes.</summary>
internal sealed class UserRef
{
    public Guid Id { get; set; }
}