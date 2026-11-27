namespace Nexora.Application.Common.Security;

/// <summary>
/// Use-case-level permission check (level 2 of 3). The HTTP attribute [HasPermission] stops a request early;
/// this one protects the use case itself, so it also holds when the Worker or the AI Copilot sends the request
/// (design 17.4 and 18.3: tools run through the same handlers as human actions, as that user).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RequiresPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}