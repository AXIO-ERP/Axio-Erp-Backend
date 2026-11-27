using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Application.Audit;
using Nexora.Application.Audit.Queries;
using Nexora.Application.Common.Models;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Audit;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/audit-logs")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class AuditLogsController(ISender sender) : ControllerBase
{
    /// <summary>Admin-only (design 24.2). Dates are ISO-8601 in UTC, e.g. from=2026-10-01T00:00:00Z.</summary>
    [HttpGet]
    [HasPermission(P.Identity.AuditRead)]
    public async Task<IActionResult> List(
        [FromQuery] string? entityType = null, [FromQuery] string? entityId = null, [FromQuery] Guid? userId = null,
        [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var filter = new AuditLogFilter(entityType, entityId, userId, from?.ToUniversalTime(), to?.ToUniversalTime());
        return Ok(await sender.Send(new GetAuditLogsQuery(filter, new PageQuery(page, pageSize)), ct));
    }
}