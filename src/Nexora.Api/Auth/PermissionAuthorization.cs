using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

using Nexora.Application.Identity.Abstractions;
using Nexora.Domain.Identity;

namespace Nexora.Api.Auth;

public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>Turns a policy name that looks like a permission code into a policy that demands that permission.</summary>
public sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!Permission.IsWellFormed(policyName))
            return await base.GetPolicyAsync(policyName);          // ordinary named policies keep working

        return new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .AddRequirements(new PermissionRequirement(policyName))
            .Build();
    }
}

/// <summary>Asks the PermissionChecker (cache-aside, design 4.3 and 16.1). The JWT carries roles, but the real answer is resolved server-side.</summary>
public sealed class PermissionAuthorizationHandler(IPermissionChecker checker) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (!Guid.TryParse(context.User.FindFirstValue("sub"), out var userId)) return;      // not satisfied → 401/403

        var ct = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        if (await checker.HasPermissionAsync(userId, requirement.Permission, ct))
            context.Succeed(requirement);
    }
}