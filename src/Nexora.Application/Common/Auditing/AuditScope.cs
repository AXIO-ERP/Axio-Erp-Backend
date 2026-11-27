namespace Nexora.Application.Common.Auditing;

/// <summary>Scoped: one instance per HTTP request / per Worker message.</summary>
public sealed class AuditScope : IAuditScope
{
    private readonly List<AuditRecord> _explicit = [];

    public string? Action { get; private set; }
    public IReadOnlyList<AuditRecord> Explicit => _explicit;

    public void Begin(string action) => Action = action;

    public void Record(string entityType, string entityId, object? oldValues = null, object? newValues = null,
        Guid? actorId = null, string? action = null)
    {
        var name = action ?? Action ?? throw new InvalidOperationException("Record() needs an action: call Begin() first or pass one.");
        _explicit.Add(new AuditRecord(name, entityType, entityId, oldValues, newValues, actorId));
    }

    public void ClearExplicit() => _explicit.Clear();
}