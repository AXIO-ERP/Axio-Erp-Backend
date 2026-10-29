using System.Security.Claims;
using Nexora.Application.Common.Interfaces;

namespace Nexora.Api.Auth;

/// <summary>Reads the caller from the validated JWT. Claim names are the raw JWT names ("sub", "employee_id"): see MapInboundClaims = false.</summary>
public sealed class CurrentUserService(IHttpContextAccessor accessor) : ICurrentUserService
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId => ParseGuid(Principal?.FindFirstValue("sub"));

    public Guid? EmployeeId => ParseGuid(Principal?.FindFirstValue("employee_id"));

    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var id) ? id : null;
}
