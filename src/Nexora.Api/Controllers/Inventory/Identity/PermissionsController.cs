using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Identity;
using Nexora.Application.Identity.Commands;
using Nexora.Application.Identity.Queries;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Identity;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/permissions")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class PermissionsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Identity.PermissionRead)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await sender.Send(new ListPermissionsQuery(), ct));

    [HttpPost]
    [HasPermission(P.Identity.PermissionCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreatePermissionRequest request, CancellationToken ct)
    {
        var permission = await sender.Send(new CreatePermissionCommand(request.Code), ct);
        return Created($"/api/v1/permissions/{permission.Id}", permission);
    }
}