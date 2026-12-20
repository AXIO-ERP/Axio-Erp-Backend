using FluentValidation;

using MediatR;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.Purchasing.Commands;

/// <summary>The rules for ONE line, shared by every command that carries lines (create and replace).</summary>
internal static class PurchaseRequestLineRules
{
    public static void Line(InlineValidator<PurchaseRequestLineInput> line)
    {
        line.RuleFor(l => l.ProductId).NotEmpty();
        line.RuleFor(l => l.Quantity).GreaterThan(0).WithMessage("A line must ask for at least one unit.");
        line.RuleFor(l => l.EstimatedUnitCost).GreaterThanOrEqualTo(0m).WithMessage("The estimated cost cannot be negative.");
        line.RuleFor(l => l.EstimatedUnitCost).Must(c => decimal.Round(c, Money.Scale) == c).WithMessage($"The estimated cost has at most {Money.Scale} decimal places.");
    }

    public static object Describe(PurchaseRequest r) => new { Lines = r.Lines.Select(l => new { l.ProductId, l.Quantity, UnitCost = l.EstimatedUnitCost.Amount }).ToList() };
}

// ───────────────────────────────────────────── Create ─────────────────────────────────────────────
/// <summary>
/// Creates a request as a Draft, or, with SubmitNow, creates it and sends it for approval in the same call (design 8.4: one POST,
/// "Insert PurchaseRequest (PendingApproval)"). The requester is always the caller: it is never read from the body.
/// </summary>
[RequiresPermission(P.Purchasing.PrCreate)]
[Auditable("PurchaseRequest.Created")]
public sealed record CreatePurchaseRequestCommand(IReadOnlyList<PurchaseRequestLineInput> Lines, bool SubmitNow) : ICommand<PurchaseRequestDto>;

public sealed class CreatePurchaseRequestCommandValidator : AbstractValidator<CreatePurchaseRequestCommand>
{
    public CreatePurchaseRequestCommandValidator()
    {
        RuleFor(x => x.Lines).NotEmpty().WithMessage("A purchase request needs at least one line.");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(PurchaseRequest.MaxLines).WithMessage($"A purchase request has at most {PurchaseRequest.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(PurchaseRequestLineRules.Line);
    }
}

public sealed class CreatePurchaseRequestCommandHandler(
    IPurchaseRequestRepository requests, IPurchaseRequestNumberGenerator numbers, IProductLookup products,
    IPurchasingUnitOfWork uow, IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<CreatePurchaseRequestCommand, PurchaseRequestDto>
{
    public async Task<PurchaseRequestDto> Handle(CreatePurchaseRequestCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var now = clock.GetUtcNow().UtcDateTime;

        await products.EnsureProductsBuyableAsync(command.Lines, ct);

        var number = await numbers.NextAsync(ct);
        var request = PurchaseRequest.CreateDraft(number, userId, now, command.Lines);
        if (command.SubmitNow) request.Submit(now);
        requests.Add(request);

        // The root row is audited automatically (status, number...). Lines are children and not IAuditedEntity, so they get an explicit row.
        audit.Record("PurchaseRequestLines", request.Id.ToString(), oldValues: null, newValues: PurchaseRequestLineRules.Describe(request), actorId: userId);

        await uow.SaveChangesAsync(ct);
        return PurchaseRequestDto.From(request);
    }
}

// ───────────────────────────────────────── Replace lines of a draft ─────────────────────────────────────────
[RequiresPermission(P.Purchasing.PrCreate)]
[Auditable("PurchaseRequest.Updated")]
public sealed record UpdatePurchaseRequestCommand(Guid Id, IReadOnlyList<PurchaseRequestLineInput> Lines) : ICommand<PurchaseRequestDto>;

public sealed class UpdatePurchaseRequestCommandValidator : AbstractValidator<UpdatePurchaseRequestCommand>
{
    public UpdatePurchaseRequestCommandValidator()
    {
        RuleFor(x => x.Lines).NotEmpty().WithMessage("A purchase request needs at least one line.");
        RuleFor(x => x.Lines.Count).LessThanOrEqualTo(PurchaseRequest.MaxLines).WithMessage($"A purchase request has at most {PurchaseRequest.MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(PurchaseRequestLineRules.Line);
    }
}

public sealed class UpdatePurchaseRequestCommandHandler(
    IPurchaseRequestRepository requests, IProductLookup products, IPurchasingUnitOfWork uow,
    IAuditScope audit, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<UpdatePurchaseRequestCommand, PurchaseRequestDto>
{
    public async Task<PurchaseRequestDto> Handle(UpdatePurchaseRequestCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var request = await requests.RequireVisibleAsync(command.Id, userId, ct);

        // 🟧 Only the owner edits, and only while it is a draft. A pending request that someone else can already see must not change under them.
        if (request.RequestedByUserId != userId)
            throw new ForbiddenException("Only the person who created a purchase request can change it.");

        await products.EnsureProductsBuyableAsync(command.Lines, ct);

        var before = PurchaseRequestLineRules.Describe(request);
        request.ReplaceLines(command.Lines, clock.GetUtcNow().UtcDateTime);
        audit.Record("PurchaseRequestLines", request.Id.ToString(), oldValues: before, newValues: PurchaseRequestLineRules.Describe(request), actorId: userId);

        await uow.SaveChangesAsync(ct);
        return PurchaseRequestDto.From(request);
    }
}

// ───────────────────────────────────────────── Submit ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.PrCreate)]
[Auditable("PurchaseRequest.Submitted")]
public sealed record SubmitPurchaseRequestCommand(Guid Id) : ICommand<PurchaseRequestDto>;

public sealed class SubmitPurchaseRequestCommandHandler(IPurchaseRequestRepository requests, IProductLookup products, IPurchasingUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<SubmitPurchaseRequestCommand, PurchaseRequestDto>
{
    public async Task<PurchaseRequestDto> Handle(SubmitPurchaseRequestCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var request = await requests.RequireVisibleAsync(command.Id, userId, ct);

        if (request.RequestedByUserId != userId)
            throw new ForbiddenException("Only the person who created a purchase request can submit it.");

        // A product may have been discontinued since the draft was saved: check again at the moment it goes to the approver.
        await products.EnsureProductsBuyableAsync(
            request.Lines.Select(l => new PurchaseRequestLineInput(l.ProductId, l.Quantity, l.EstimatedUnitCost.Amount)).ToList(), ct);

        request.Submit(clock.GetUtcNow().UtcDateTime);
        await uow.SaveChangesAsync(ct);
        return PurchaseRequestDto.From(request);
    }
}

// ───────────────────────────────────────────── Delete a draft ─────────────────────────────────────────────
/// <summary>🟧 Only a Draft can be deleted (a hard delete: nobody else ever saw it). A submitted request is part of the record and stays.</summary>
[RequiresPermission(P.Purchasing.PrCreate)]
[Auditable("PurchaseRequest.Deleted")]
public sealed record DeletePurchaseRequestCommand(Guid Id) : ICommand;

public sealed class DeletePurchaseRequestCommandHandler(IPurchaseRequestRepository requests, IPurchasingUnitOfWork uow, ICurrentUserService currentUser)
    : IRequestHandler<DeletePurchaseRequestCommand>
{
    public async Task Handle(DeletePurchaseRequestCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var request = await requests.RequireVisibleAsync(command.Id, userId, ct);

        if (request.RequestedByUserId != userId)
            throw new ForbiddenException("Only the person who created a purchase request can delete it.");
        if (request.Status != PurchaseRequestStatus.Draft)
            throw new DomainException("PR_NOT_DRAFT", "Only a draft purchase request can be deleted.");

        requests.Remove(request);
        await uow.SaveChangesAsync(ct);
    }
}

// ───────────────────────────────────────────── Approve ─────────────────────────────────────────────
/// <summary>
/// Design 8.2: PendingApproval → Approved, by a Purchasing Manager (A-7), never by the requester. NOT [RetryOnConcurrency] on purpose:
/// when two managers click at once, the RowVersion check fails one of them with a 409, and re-running the handler would only
/// discover "not pending any more". The 409 IS the right answer for the loser.
/// </summary>
[RequiresPermission(P.Purchasing.PrApprove)]
[Auditable("PurchaseRequest.Approved")]
public sealed record ApprovePurchaseRequestCommand(Guid Id) : ICommand<PurchaseRequestDto>;

public sealed class ApprovePurchaseRequestCommandHandler(IPurchaseRequestRepository requests, IPurchasingUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<ApprovePurchaseRequestCommand, PurchaseRequestDto>
{
    public async Task<PurchaseRequestDto> Handle(ApprovePurchaseRequestCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var request = await requests.RequireVisibleAsync(command.Id, userId, ct);

        request.Approve(userId, clock.GetUtcNow().UtcDateTime);        // 422 PR_NOT_PENDING / PR_SELF_APPROVAL come from the aggregate
        await uow.SaveChangesAsync(ct);                                // 409 from RowVersion if someone decided in the meantime
        return PurchaseRequestDto.From(request);
    }
}

// ───────────────────────────────────────────── Reject ─────────────────────────────────────────────
[RequiresPermission(P.Purchasing.PrApprove)]
[Auditable("PurchaseRequest.Rejected")]
public sealed record RejectPurchaseRequestCommand(Guid Id, string Reason) : ICommand<PurchaseRequestDto>;

public sealed class RejectPurchaseRequestCommandValidator : AbstractValidator<RejectPurchaseRequestCommand>
{
    public RejectPurchaseRequestCommandValidator() =>
        RuleFor(x => x.Reason).NotEmpty().WithMessage("A rejection needs a reason.").MaximumLength(PurchaseRequest.ReasonMaxLength);
}

public sealed class RejectPurchaseRequestCommandHandler(IPurchaseRequestRepository requests, IPurchasingUnitOfWork uow, ICurrentUserService currentUser, TimeProvider clock)
    : IRequestHandler<RejectPurchaseRequestCommand, PurchaseRequestDto>
{
    public async Task<PurchaseRequestDto> Handle(RejectPurchaseRequestCommand command, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        var request = await requests.RequireVisibleAsync(command.Id, userId, ct);

        // Schema v2 has no RejectedBy column: the audit row's UserId and the event carry who rejected (🟧).
        request.Reject(userId, command.Reason, clock.GetUtcNow().UtcDateTime);
        await uow.SaveChangesAsync(ct);
        return PurchaseRequestDto.From(request);
    }
}