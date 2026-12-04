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

/// <summary>Stock levels, the movement ledger, adjustments and transfers. Reservation has NO endpoint: only Sales (Week 7) calls it, in-process.</summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/inventory")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class InventoryController(ISender sender) : ControllerBase
{
    // ── Levels ──────────────────────────────────────────────────────────────────────────────────
    [HttpGet("stock")]
    [HasPermission(P.Inventory.StockRead)]
    public async Task<IActionResult> GetStock(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] Guid? productId = null,
        [FromQuery] Guid? warehouseId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new GetStockLevelsQuery(new PageQuery(page, pageSize, search, sort), productId, warehouseId), ct));

    /// <summary>Active products whose sellable stock is at or below their minimum level (the Week 9 alert evaluator reuses this rule).</summary>
    [HttpGet("stock/low")]
    [HasPermission(P.Inventory.StockRead)]
    public async Task<IActionResult> GetLowStock(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? warehouseId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new GetLowStockQuery(new PageQuery(page, pageSize, null, null), warehouseId), ct));

    // ── Ledger ──────────────────────────────────────────────────────────────────────────────────
    [HttpGet("movements")]
    [HasPermission(P.Inventory.MovementRead)]
    public async Task<IActionResult> ListMovements(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sort = null,
        [FromQuery] Guid? productId = null,
        [FromQuery] Guid? warehouseId = null,
        [FromQuery] MovementType? type = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] string? referenceType = null,
        [FromQuery] Guid? referenceId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListMovementsQuery(
            new PageQuery(page, pageSize, null, sort), productId, warehouseId, type, fromUtc, toUtc, referenceType, referenceId), ct));

    // ── Adjustments ─────────────────────────────────────────────────────────────────────────────
    [HttpPost("adjustments")]
    [HasPermission(P.Inventory.StockAdjust)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]    // INSUFFICIENT_STOCK, WAREHOUSE_INACTIVE, concurrency
    public async Task<IActionResult> Adjust(AdjustStockRequest request, CancellationToken ct)
    {
        var lines = (request.Lines ?? []).Select(l => new AdjustmentLineInput(l.ProductId, l.QuantityChange, l.BatchId, l.SerialNumberId)).ToList();
        var adjustment = await sender.Send(new AdjustStockCommand(request.WarehouseId, request.ReasonCode, lines), ct);
        return CreatedAtAction(nameof(GetAdjustment), new { version = "1", id = adjustment.Id }, adjustment);
    }

    [HttpGet("adjustments/{id:guid}")]
    [HasPermission(P.Inventory.StockRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAdjustment(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetAdjustmentQuery(id), ct));

    // ── Transfers ───────────────────────────────────────────────────────────────────────────────
    [HttpPost("transfers")]
    [HasPermission(P.Inventory.StockTransfer)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Transfer(TransferStockRequest request, CancellationToken ct)
    {
        var lines = (request.Lines ?? []).Select(l => new TransferLineInput(l.ProductId, l.Quantity, l.BatchId, l.SerialNumberId)).ToList();
        var transfer = await sender.Send(new TransferStockCommand(request.FromWarehouseId, request.ToWarehouseId, lines), ct);
        return CreatedAtAction(nameof(GetTransfer), new { version = "1", id = transfer.Id }, transfer);
    }

    [HttpGet("transfers/{id:guid}")]
    [HasPermission(P.Inventory.StockRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTransfer(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetTransferQuery(id), ct));
}