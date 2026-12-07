using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Identity;
using Nexora.Application.Common.Models;
using Nexora.Application.Identity.Commands;
using Nexora.Application.Identity.Queries;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Identity;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/users")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class UsersController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Identity.UserRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? search = null,
        [FromQuery] string? sort = null, [FromQuery] bool? isActive = null, CancellationToken ct = default) =>
        Ok(await sender.Send(new ListUsersQuery(new PageQuery(page, pageSize, search, sort), isActive), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Identity.UserRead)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) => Ok(await sender.Send(new GetUserQuery(id), ct));

    [HttpGet("{id:guid}/effective-permissions")]
    [HasPermission(P.Identity.UserRead)]
    public async Task<IActionResult> EffectivePermissions(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetUserEffectivePermissionsQuery(id), ct));

    [HttpPost]
    [HasPermission(P.Identity.UserCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CreateUserRequest request, CancellationToken ct)
    {
        var user = await sender.Send(new CreateUserCommand(request.Email, request.FullName, request.Password, request.RoleIds ?? [], request.Scopes), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = user.Id }, user);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(P.Identity.UserUpdate)]
    public async Task<IActionResult> Update(Guid id, UpdateUserRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new UpdateUserCommand(id, request.FullName), ct));

    [HttpPut("{id:guid}/roles")]
    [HasPermission(P.Identity.UserAssignRole)]
    public async Task<IActionResult> SetRoles(Guid id, SetUserRolesRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SetUserRolesCommand(id, request.RoleIds ?? []), ct));

    [HttpPut("{id:guid}/scopes")]
    [HasPermission(P.Identity.UserAssignRole)]
    public async Task<IActionResult> SetScopes(Guid id, SetUserScopesRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new SetUserScopesCommand(id, request.Scopes ?? []), ct));

    [HttpPost("{id:guid}/activate")]
    [HasPermission(P.Identity.UserUpdate)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct) => Ok(await sender.Send(new SetUserActiveCommand(id, true), ct));

    [HttpPost("{id:guid}/deactivate")]
    [HasPermission(P.Identity.UserUpdate)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct) => Ok(await sender.Send(new SetUserActiveCommand(id, false), ct));
}