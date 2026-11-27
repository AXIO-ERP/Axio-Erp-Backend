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
[Route("api/v{version:apiVersion}/roles")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class RolesController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Identity.RoleRead)]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await sender.Send(new ListRolesQuery(), ct));

    [HttpGet("{id:int}")]
    [HasPermission(P.Identity.RoleRead)]
    public async Task<IActionResult> GetById(int id, CancellationToken ct) => Ok(await sender.Send(new GetRoleQuery(id), ct));

    [HttpPost]
    [HasPermission(P.Identity.RoleManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CreateRoleRequest request, CancellationToken ct)
    {
        var role = await sender.Send(new CreateRoleCommand(request.Name, request.PermissionCodes), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = role.Id }, role);
    }

    [HttpPut("{id:int}/permissions")]
    [HasPermission(P.Identity.RoleManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]   // built-in role
    public async Task<IActionResult> SetPermissions(int id, SetRolePermissionsRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SetRolePermissionsCommand(id, request.PermissionCodes ?? []), ct));

    [HttpDelete("{id:int}")]
    [HasPermission(P.Identity.RoleManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await sender.Send(new DeleteRoleCommand(id), ct);
        return NoContent();
    }
}