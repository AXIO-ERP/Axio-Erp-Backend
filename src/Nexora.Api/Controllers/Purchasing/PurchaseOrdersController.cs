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
[Route("api/v{version:apiVersion}/purchase-orders")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class PurchaseOrdersController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Purchasing.PoRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] PurchaseOrderStatus? status = null,
        [FromQuery] Guid? supplierId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListPurchaseOrdersQuery(new PageQuery(page, pageSize, search, sort), status, supplierId), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Purchasing.PoRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetPurchaseOrderByIdQuery(id), ct));

    /// <summary>
    /// Orders an APPROVED purchase request from a supplier. 422 PO_REQUEST_NOT_APPROVED / SUPPLIER_INACTIVE, 409 PR_ALREADY_ORDERED / PRODUCT_INACTIVE,
    /// 400 when the request or supplier does not exist.
    /// </summary>
    [HttpPost]
    [HasPermission(P.Purchasing.PoCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreatePurchaseOrderRequest request, CancellationToken ct)
    {
        var terms = (request.Lines ?? []).Select(l => new PurchaseOrderLineTerms(l.ProductId, l.UnitPrice, l.AllowOverReceipt)).ToList();
        var created = await sender.Send(new CreatePurchaseOrderCommand(request.PurchaseRequestId, request.SupplierId, request.ExpectedDeliveryDate, terms), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = created.Id }, created);
    }

    /// <summary>🟧 Only an order that has received nothing can be cancelled (422 PO_NOT_CANCELLABLE otherwise). Uses the same permission as creating one.</summary>
    [HttpPost("{id:guid}/cancel")]
    [HasPermission(P.Purchasing.PoCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new CancelPurchaseOrderCommand(id), ct));
}