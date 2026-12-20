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
[Route("api/v{version:apiVersion}/purchase-requests")]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse), StatusCodes.Status403Forbidden)]
public sealed class PurchaseRequestsController(ISender sender) : ControllerBase
{
    private static IReadOnlyList<PurchaseRequestLineInput> ToLines(IReadOnlyList<PurchaseRequestLineRequest>? lines) =>
        (lines ?? []).Select(l => new PurchaseRequestLineInput(l.ProductId, l.Quantity, l.EstimatedUnitCost)).ToList();

    // ── Reads ───────────────────────────────────────────────────────────────────────────────────
    /// <summary><c>mine=true</c> narrows the list to the caller's own requests. Other people's Drafts never appear.</summary>
    [HttpGet]
    [HasPermission(P.Purchasing.PrRead)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null,
        [FromQuery] PurchaseRequestStatus? status = null,
        [FromQuery] bool mine = false,
        CancellationToken ct = default) =>
        Ok(await sender.Send(new ListPurchaseRequestsQuery(new PageQuery(page, pageSize, search, sort), status, mine), ct));

    [HttpGet("{id:guid}")]
    [HasPermission(P.Purchasing.PrRead)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new GetPurchaseRequestByIdQuery(id), ct));

    // ── Writes ──────────────────────────────────────────────────────────────────────────────────
    [HttpPost]
    [HasPermission(P.Purchasing.PrCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CreatePurchaseRequestRequest request, CancellationToken ct)
    {
        var created = await sender.Send(new CreatePurchaseRequestCommand(ToLines(request.Lines), request.SubmitNow), ct);
        return CreatedAtAction(nameof(GetById), new { version = "1", id = created.Id }, created);
    }

    /// <summary>Replaces the lines of a Draft. Anything that is not a Draft is a 422; someone else's Draft is a 404.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(P.Purchasing.PrCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Update(Guid id, UpdatePurchaseRequestRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new UpdatePurchaseRequestCommand(id, ToLines(request.Lines)), ct));

    [HttpPost("{id:guid}/submit")]
    [HasPermission(P.Purchasing.PrCreate)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Submit(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new SubmitPurchaseRequestCommand(id), ct));

    /// <summary>Only Drafts can be deleted, and only by their owner. Submitted requests are history.</summary>
    [HttpDelete("{id:guid}")]
    [HasPermission(P.Purchasing.PrCreate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await sender.Send(new DeletePurchaseRequestCommand(id), ct);
        return NoContent();
    }

    // ── The decision (design A-7: only the Purchasing Manager) ──────────────────────────────────
    /// <summary>
    /// 422 PR_SELF_APPROVAL when the caller filed the request; 422 PR_NOT_PENDING when it was already decided;
    /// 409 when two approvers press the button at the same instant (the loser retries and then sees PR_NOT_PENDING).
    /// </summary>
    [HttpPost("{id:guid}/approve")]
    [HasPermission(P.Purchasing.PrApprove)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct) =>
        Ok(await sender.Send(new ApprovePurchaseRequestCommand(id), ct));

    [HttpPost("{id:guid}/reject")]
    [HasPermission(P.Purchasing.PrApprove)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Reject(Guid id, RejectPurchaseRequestRequest request, CancellationToken ct) =>
        Ok(await sender.Send(new RejectPurchaseRequestCommand(id, request.Reason ?? ""), ct));
}