using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Purchasing;
using Nexora.Application.Common.Models;
using Nexora.Application.Purchasing.Commands;
using Nexora.Application.Purchasing.Queries;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Purchasing;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/suppliers")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class SuppliersController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Purchasing.SupplierRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListSuppliersQuery(new PageQuery(page, pageSize, search, sort), isActive), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Purchasing.SupplierRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetSupplierByIdQuery(id), ct));

    [HttpPost]
    [HasPermission(P.Purchasing.SupplierManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(SupplierRequest request, CancellationToken ct)
    {
        var supplier = await sender.Send(new CreateSupplierCommand(request.Name, request.Email, request.Phone), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = supplier.Id }, supplier);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(P.Purchasing.SupplierManage)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(Guid id, SupplierRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new UpdateSupplierCommand(id, request.Name, request.Email, request.Phone), ct));

    /// <summary>A deactivated supplier stays in history but cannot receive new orders (Week 5).</summary>
    [HttpPost("{id:guid}/deactivate")]
    [HasPermission(P.Purchasing.SupplierManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        await sender.Send(new DeactivateSupplierCommand(id), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/activate")]
    [HasPermission(P.Purchasing.SupplierManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct)
    {
        await sender.Send(new ActivateSupplierCommand(id), ct);
        return NoContent();
    }

    /// <summary>Soft delete (the row stays; every query hides it). Week 5 adds the "open purchase orders" guard.</summary>
    [HttpDelete("{id:guid}")]
    [HasPermission(P.Purchasing.SupplierManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await sender.Send(new DeleteSupplierCommand(id), ct);
        return NoContent();
    }
}