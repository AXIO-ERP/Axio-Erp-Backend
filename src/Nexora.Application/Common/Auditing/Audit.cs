namespace Nexora.Application.Common.Auditing;

/// <summary>
/// Marks a COMMAND whose effects must be audited (design 24.2). The action name is what the audit row says happened,
/// e.g. "Role.PermissionsChanged". Entity changes made while the command runs are captured automatically.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AuditableAttribute(string action) : Attribute
{
    public string Action { get; } = action;
}

/// <summary>An audit row that is not an entity diff (e.g. "User logged in"): the handler describes it explicitly.</summary>
public sealed record AuditRecord(string Action, string EntityType, string EntityId, object? OldValues, object? NewValues, Guid? ActorId);

/// <summary>
/// Per-request audit context. The AuditBehavior opens it; the persistence layer reads it inside SaveChanges,
/// so audit rows commit in the SAME transaction as the business change.
/// </summary>
public interface IAuditScope
{
    /// <summary>Null when the running request is not an [Auditable] command.</summary>
    string? Action { get; }
    IReadOnlyList<AuditRecord> Explicit { get; }

    void Begin(string action);
    void Record(string entityType, string entityId, object? oldValues = null, object? newValues = null, Guid? actorId = null, string? action = null);
    void ClearExplicit();
}