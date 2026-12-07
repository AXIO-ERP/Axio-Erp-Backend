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
[Route("api/v{version:apiVersion}/users/{userId:guid}/permission-exceptions")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
public sealed class UserPermissionExceptionsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Identity.UserPermissionExceptionView)]
    public async Task<IActionResult> List(Guid userId, CancellationToken ct) =>
        Ok(await sender.Send(new GetUserPermissionExceptionsQuery(userId), ct));

    [HttpPost]
    [HasPermission(P.Identity.UserPermissionExceptionManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(Guid userId, CreateUserPermissionExceptionRequest request, CancellationToken ct)
    {
        var created = await sender.Send(new CreateUserPermissionExceptionCommand(
            userId, request.PermissionId, request.Effect, request.Reason, request.ExpiresAtUtc), ct);

        return Created($"/api/v1/users/{userId}/permission-exceptions/{created.Id}", created);
    }

    [HttpPut("{exceptionId:guid}")]
    [HasPermission(P.Identity.UserPermissionExceptionManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Update(Guid userId, Guid exceptionId, UpdateUserPermissionExceptionRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new UpdateUserPermissionExceptionCommand(
            userId, exceptionId, request.Effect, request.Reason, request.ExpiresAtUtc), ct));

    [HttpDelete("{exceptionId:guid}")]
    [HasPermission(P.Identity.UserPermissionExceptionManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid userId, Guid exceptionId, CancellationToken ct)
    {
        await sender.Send(new DeleteUserPermissionExceptionCommand(userId, exceptionId), ct);
        return NoContent();
    }
}