using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Inventory;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Commands;
using Nexora.Application.Inventory.Queries;

namespace Nexora.Api.Controllers.Inventory;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/warehouses")]
public sealed class WarehousesController(ISender sender) : ControllerBase
{
    // Week 2: [Authorize(Policy = "inventory.warehouse.create")]
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateWarehouseRequest request, CancellationToken ct)
    {
        var warehouse = await sender.Send(new CreateWarehouseCommand(request.Code, request.Name, request.Address), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = warehouse.Id }, warehouse);
    }

    // Week 2: [Authorize(Policy = "inventory.warehouse.read")]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetWarehouseByIdQuery(id), ct));

    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListWarehousesQuery(new PageQuery(page, pageSize, search, sort), isActive), ct));
}


