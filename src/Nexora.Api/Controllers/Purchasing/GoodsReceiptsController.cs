using Asp.Versioning;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Contracts.Purchasing;
using Nexora.Application.Common.Models;
using Nexora.Application.Purchasing.Commands;
using Nexora.Application.Purchasing.Queries;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.Controllers.Purchasing;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/goods-receipts")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class GoodsReceiptsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Purchasing.GrRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] Guid? purchaseOrderId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListGoodsReceiptsQuery(new PageQuery(page, pageSize, search, sort), purchaseOrderId), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Purchasing.GrRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetGoodsReceiptByIdQuery(id), ct));

    /// <summary>
    /// Records goods that arrived against an order AND puts them into stock, in ONE transaction: both happen or neither does.
    /// 422 PO_NOT_RECEIVABLE / GR_EXCEEDS_ORDERED / GR_LINE_NOT_ON_ORDER, 409 WAREHOUSE_INACTIVE or a 409 CONCURRENCY_CONFLICT after one automatic retry,
    /// 400 for an unknown order, warehouse, batch or serial number (they are ids in the body).
    /// </summary>
    [HttpPost]
    [HasPermission(P.Purchasing.GrCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Record(RecordGoodsReceiptRequest request, CancellationToken ct)
    {
        var lines = (request.Lines ?? []).Select(l => new GoodsReceiptLineInput(l.PurchaseOrderLineId, l.Quantity, l.BatchId, l.SerialNumberIds)).ToList();
        var created = await sender.Send(new RecordGoodsReceiptCommand(request.PurchaseOrderId, request.WarehouseId, lines), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = created.Id }, created);
    }
}