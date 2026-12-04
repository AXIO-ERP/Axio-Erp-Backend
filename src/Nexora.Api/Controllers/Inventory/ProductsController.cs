using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Inventory;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Commands;
using Nexora.Application.Inventory.Queries;
using Nexora.Domain.Inventory;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Inventory;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/products")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class ProductsController(ISender sender) : ControllerBase
{
    // ── Reads ───────────────────────────────────────────────────────────────────────────────────
    [HttpGet]
    [HasPermission(P.Inventory.ProductRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] int? categoryId = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListProductsQuery(new PageQuery(page, pageSize, search, sort), categoryId, isActive), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Inventory.ProductRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetProductByIdQuery(id), ct));

    /// <summary>The scanner endpoint (design 36): the frontend reads the code, the backend looks it up. A barcode holds only letters, digits and hyphens, so it is safe in a URL.</summary>
    [HttpGet("by-barcode/{barcode}")]
    [HasPermission(P.Inventory.ProductRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByBarcode(string barcode, CancellationToken ct) =>
        Ok(await sender.Send(new GetProductByBarcodeQuery(barcode), ct));

    // ── Writes ──────────────────────────────────────────────────────────────────────────────────
    [HttpPost]
    [HasPermission(P.Inventory.ProductCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CreateProductRequest request, CancellationToken ct)
    {
        var product = await sender.Send(new CreateProductCommand(
            request.Sku, request.Name, request.CategoryId, request.Barcode,
            request.UnitPrice, request.UnitCost, request.MinStockLevel,
            request.TracksBatches, request.TracksSerials), ct);

        return CreatedAtAction(nameof(GetById), new { version = "1", id = product.Id }, product);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(P.Inventory.ProductUpdate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, UpdateProductRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new UpdateProductCommand(
            id, request.Name, request.CategoryId, request.Barcode, request.UnitPrice, request.UnitCost, request.MinStockLevel), ct));

    /// <summary>Discontinues the product: it stays in history, but can no longer be reserved or sold.</summary>
    [HttpPost("{id:guid}/deactivate")]
    [HasPermission(P.Inventory.ProductUpdate)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new DeactivateProductCommand(id), ct));

    [HttpPost("{id:guid}/activate")]
    [HasPermission(P.Inventory.ProductUpdate)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new ActivateProductCommand(id), ct));

    /// <summary>Soft delete. 409 while any unit is on hand. Frees the SKU and barcode for reuse.</summary>
    [HttpDelete("{id:guid}")]
    [HasPermission(P.Inventory.ProductUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await sender.Send(new DeleteProductCommand(id), ct);
        return NoContent();
    }

    // ── Batches ─────────────────────────────────────────────────────────────────────────────────
    [HttpGet("{productId:guid}/batches")]
    [HasPermission(P.Inventory.StockRead)]
    public async Task<IActionResult> ListBatches(Guid productId, CancellationToken ct) =>
        Ok(await sender.Send(new ListBatchesQuery(productId), ct));

    [HttpPost("{productId:guid}/batches")]
    [HasPermission(P.Inventory.StockAdjust)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateBatch(Guid productId, CreateBatchRequest request, CancellationToken ct)
    {
        var batch = await sender.Send(new CreateBatchCommand(productId, request.BatchNumber, request.ExpirationDate, request.ReceivedDate), ct);
        return CreatedAtAction(nameof(ListBatches), new { version = "1", productId }, batch);
    }

    // ── Serial numbers ──────────────────────────────────────────────────────────────────────────
    [HttpGet("{productId:guid}/serials")]
    [HasPermission(P.Inventory.StockRead)]
    public async Task<IActionResult> ListSerials(
        Guid productId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] SerialStatus? status = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListSerialsQuery(productId, new PageQuery(page, pageSize, search, null), status), ct));

    /// <summary>Registers up to 500 serial numbers in one call. Registering a serial does NOT put it on a shelf: a +1 stock movement does.</summary>
    [HttpPost("{productId:guid}/serials")]
    [HasPermission(P.Inventory.StockAdjust)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterSerials(Guid productId, RegisterSerialsRequest request, CancellationToken ct)
    {
        var serials = await sender.Send(new RegisterSerialsCommand(productId, request.SerialValues ?? []), ct);
        return CreatedAtAction(nameof(ListSerials), new { version = "1", productId }, serials);
    }
}