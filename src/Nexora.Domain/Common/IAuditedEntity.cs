namespace Nexora.Domain.Common;

/// <summary>
/// Marker: changes to this entity are written to audit.AuditLogs (old/new values) whenever the
/// running command is [Auditable]. Opt-in, so high-volume tables never flood the audit log.
/// </summary>
public interface IAuditedEntity { }