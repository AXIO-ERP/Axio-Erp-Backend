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
[Route("api/v{version:apiVersion}/supplier-invoices")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class SupplierInvoicesController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(P.Purchasing.InvoiceRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] SupplierInvoiceStatus? status = null,
        [FromQuery] Guid? supplierId = null,
        [FromQuery] Guid? purchaseOrderId = null,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListSupplierInvoicesQuery(new PageQuery(page, pageSize, search, sort), status, supplierId, purchaseOrderId), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Purchasing.InvoiceRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetSupplierInvoiceByIdQuery(id), ct));

    /// <summary>
    /// Records a supplier invoice against an order that has received goods. 422 INVOICE_NO_RECEIPT / INVOICE_TOTAL_MISMATCH,
    /// 409 INVOICE_DUPLICATE (the same supplier cannot bill the same number twice), 400 for an unknown order or product.
    /// </summary>
    [HttpPost]
    [HasPermission(P.Purchasing.InvoiceCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Record(RecordSupplierInvoiceRequest request, CancellationToken ct)
    {
        var lines = (request.Lines ?? [])
            .Select(l => new SupplierInvoiceLineInput(l.ProductId, l.Description ?? "", l.Quantity, l.UnitPrice, l.TaxRate)).ToList();
        var created = await sender.Send(new RecordSupplierInvoiceCommand(
            request.PurchaseOrderId, request.InvoiceNumber ?? "", request.InvoiceDate, request.DueDate, request.TaxAmount, request.Amount, lines), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = created.Id }, created);
    }

    /// <summary>🟧 Pending → Paid. 422 INVOICE_NOT_PENDING when it already left Pending. Uses <c>invoice.create</c>: Schema v2 and the design name no separate "pay" permission.</summary>
    [HttpPost("{id:guid}/pay")]
    [HasPermission(P.Purchasing.InvoiceCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Pay(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new MarkSupplierInvoicePaidCommand(id), ct));

    /// <summary>🟧 Pending → Disputed (and no way back).</summary>
    [HttpPost("{id:guid}/dispute")]
    [HasPermission(P.Purchasing.InvoiceCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Dispute(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new DisputeSupplierInvoiceCommand(id), ct));
}