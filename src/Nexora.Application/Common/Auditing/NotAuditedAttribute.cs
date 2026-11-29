namespace Nexora.Application.Common.Auditing;

/// <summary>
/// The written, reviewed exception to "a permission-guarded command is also [Auditable]" (the Week 2 architecture guard).
/// Design 24.2 audits actions of approval, authorization or financial significance. Pure lookup data, such as the
/// category tree, is none of those. Saying so with a reason in the code is the point: the exemption list is visible
/// in review, and the architecture test prints it. An exemption without a reason is a test failure.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class NotAuditedAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
