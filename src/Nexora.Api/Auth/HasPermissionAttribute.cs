using Microsoft.AspNetCore.Authorization;

namespace Nexora.Api.Auth;

/// <summary>
/// Endpoint-level permission check (level 1 of 3): [HasPermission(Permissions.Inventory.ProductCreate)].
/// The permission code IS the policy name; PermissionPolicyProvider builds the policy on demand, so adding a
/// permission never means editing a central policy list.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class HasPermissionAttribute(string permission) : AuthorizeAttribute(permission)
{
    public string Permission { get; } = permission;
}
