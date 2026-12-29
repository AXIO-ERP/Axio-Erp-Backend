using FluentAssertions;

using FluentValidation;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Purchasing.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.UnitTests.Purchasing;

public class CreatePurchaseRequestTests
{
    private readonly PurchasingWorld _w = new();

    private CreatePurchaseRequestCommandHandler Handler(Guid? user = null) =>
        new(_w.Requests, _w.Numbers, _w.Products, _w.Db, _w.Audit, _w.As(user ?? _w.Requester), _w.Clock);

    private PurchaseRequestLineInput Line(string sku = "SKU-1", int qty = 10, decimal cost = 2.5m, bool active = true) =>
        new(_w.Products.Add(sku, active).Id, qty, cost);

    [Fact]
    public async Task A_new_request_is_a_draft_owned_by_the_caller_with_the_next_number()
    {
        var dto = await Handler().Handle(new CreatePurchaseRequestCommand([Line(), Line("SKU-2", 4, 10m)], SubmitNow: false), default);

        dto.Status.Should().Be("Draft");
        dto.RequestNumber.Should().Be("PR-000001");
        dto.RequestedByUserId.Should().Be(_w.Requester);
        dto.EstimatedTotal.Should().Be(65m);
        dto.Lines.Should().HaveCount(2);
        _w.Db.Requests.Should().ContainSingle();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task A_draft_says_nothing_to_the_outside_world()
    {
        await Handler().Handle(new CreatePurchaseRequestCommand([Line()], false), default);

        _w.Db.Requests.Single().DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task Submitting_in_the_same_call_creates_a_pending_request_and_raises_the_event()
    {
        var dto = await Handler().Handle(new CreatePurchaseRequestCommand([Line()], SubmitNow: true), default);

        dto.Status.Should().Be("PendingApproval");
        _w.Db.Requests.Single().DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestSubmitted>();
    }

    [Fact]
    public async Task The_numbers_keep_counting()
    {
        await Handler().Handle(new CreatePurchaseRequestCommand([Line()], false), default);
        var second = await Handler().Handle(new CreatePurchaseRequestCommand([Line("SKU-2")], false), default);

        second.RequestNumber.Should().Be("PR-000002");
    }

    [Fact]
    public async Task The_line_changes_get_their_own_audit_row()
    {
        await Handler().Handle(new CreatePurchaseRequestCommand([Line()], false), default);

        var row = _w.Audit.Explicit.Should().ContainSingle().Which;
        row.EntityType.Should().Be("PurchaseRequestLines");
        row.OldValues.Should().BeNull();
        row.NewValues.Should().NotBeNull();
        row.ActorId.Should().Be(_w.Requester);
    }

    [Fact]
    public async Task A_product_that_does_not_exist_is_a_400_naming_the_line()
    {
        var act = () => Handler().Handle(new CreatePurchaseRequestCommand([Line(), new(Guid.NewGuid(), 1, 1m)], false), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("Lines[1].ProductId");
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task A_discontinued_product_is_a_409_PRODUCT_INACTIVE()
    {
        var act = () => Handler().Handle(new CreatePurchaseRequestCommand([Line("OLD", active: false)], false), default);

        var error = (await act.Should().ThrowAsync<ConflictException>()).Which;
        error.Code.Should().Be("PRODUCT_INACTIVE");
        error.Details!.Single().Field.Should().Be("Lines[0].ProductId");
    }

    [Fact]
    public async Task The_same_product_twice_is_refused_by_the_aggregate_as_a_422()
    {
        var product = _w.Products.Add("SKU-1");

        var act = () => Handler().Handle(new CreatePurchaseRequestCommand([new(product.Id, 1, 1m), new(product.Id, 2, 1m)], false), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_DUPLICATE_PRODUCT");
    }

    [Fact]
    public async Task Without_a_signed_in_user_nothing_happens()
    {
        var act = () => new CreatePurchaseRequestCommandHandler(_w.Requests, _w.Numbers, _w.Products, _w.Db, _w.Audit, _w.As(null), _w.Clock)
            .Handle(new CreatePurchaseRequestCommand([Line()], false), default);

        await act.Should().ThrowAsync<UnauthorizedException>();
    }
}

public class EditAndSubmitPurchaseRequestTests
{
    private readonly PurchasingWorld _w = new();

    private UpdatePurchaseRequestCommandHandler Update(Guid user) => new(_w.Requests, _w.Products, _w.Db, _w.Audit, _w.As(user), _w.Clock);
    private SubmitPurchaseRequestCommandHandler Submit(Guid user) => new(_w.Requests, _w.Products, _w.Db, _w.As(user), _w.Clock);
    private DeletePurchaseRequestCommandHandler Delete(Guid user) => new(_w.Requests, _w.Db, _w.As(user));

    [Fact]
    public async Task The_owner_can_replace_the_lines_of_a_draft_and_the_change_is_audited_old_and_new()
    {
        var pr = _w.Existing(PurchaseRequestStatus.Draft);
        var product = _w.Products.Add("NEW");

        var dto = await Update(_w.Requester).Handle(new UpdatePurchaseRequestCommand(pr.Id, [new(product.Id, 9, 3m)]), default);

        dto.Lines.Should().ContainSingle().Which.Quantity.Should().Be(9);
        var row = _w.Audit.Explicit.Should().ContainSingle().Which;
        row.OldValues.Should().NotBeNull();
        row.NewValues.Should().NotBeNull();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task Someone_elses_draft_does_not_exist_for_you()
    {
        var pr = _w.Existing(PurchaseRequestStatus.Draft);
        var product = _w.Products.Add("NEW");

        var act = () => Update(Guid.NewGuid()).Handle(new UpdatePurchaseRequestCommand(pr.Id, [new(product.Id, 1, 1m)]), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Someone_elses_submitted_request_is_visible_but_not_yours_to_change()
    {
        var pr = _w.Existing(PurchaseRequestStatus.PendingApproval);
        var product = _w.Products.Add("NEW");

        var act = () => Update(_w.Manager).Handle(new UpdatePurchaseRequestCommand(pr.Id, [new(product.Id, 1, 1m)]), default);

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task The_owner_cannot_edit_a_request_after_submitting_it()
    {
        var pr = _w.Existing(PurchaseRequestStatus.PendingApproval);
        var product = _w.Products.Add("NEW");

        var act = () => Update(_w.Requester).Handle(new UpdatePurchaseRequestCommand(pr.Id, [new(product.Id, 1, 1m)]), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_NOT_DRAFT");
    }

    [Fact]
    public async Task Submitting_a_draft_makes_it_pending_and_raises_the_event()
    {
        var pr = _w.Existing(PurchaseRequestStatus.Draft);

        var dto = await Submit(_w.Requester).Handle(new SubmitPurchaseRequestCommand(pr.Id), default);

        dto.Status.Should().Be("PendingApproval");
        pr.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestSubmitted>();
    }

    [Fact]
    public async Task A_product_discontinued_since_the_draft_was_saved_blocks_the_submit()
    {
        var pr = _w.Existing(PurchaseRequestStatus.Draft);
        _w.Products.Products[pr.Lines.Single().ProductId] = _w.Products.Products[pr.Lines.Single().ProductId] with { IsActive = false };

        var act = () => Submit(_w.Requester).Handle(new SubmitPurchaseRequestCommand(pr.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PRODUCT_INACTIVE");
        pr.Status.Should().Be(PurchaseRequestStatus.Draft);
    }

    [Fact]
    public async Task Only_the_owner_submits_and_other_peoples_drafts_are_invisible()
    {
        var draft = _w.Existing(PurchaseRequestStatus.Draft);
        await FluentActions.Invoking(() => Submit(_w.Manager).Handle(new SubmitPurchaseRequestCommand(draft.Id), default)).Should().ThrowAsync<NotFoundException>();

        var pending = _w.Existing(PurchaseRequestStatus.PendingApproval);
        await FluentActions.Invoking(() => Submit(_w.Manager).Handle(new SubmitPurchaseRequestCommand(pending.Id), default)).Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task The_owner_can_delete_a_draft_and_it_is_really_gone()
    {
        var pr = _w.Existing(PurchaseRequestStatus.Draft);

        await Delete(_w.Requester).Handle(new DeletePurchaseRequestCommand(pr.Id), default);

        _w.Db.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_submitted_request_cannot_be_deleted()
    {
        var pr = _w.Existing(PurchaseRequestStatus.PendingApproval);

        var act = () => Delete(_w.Requester).Handle(new DeletePurchaseRequestCommand(pr.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_NOT_DRAFT");
        _w.Db.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Nobody_deletes_somebody_elses_draft()
    {
        var pr = _w.Existing(PurchaseRequestStatus.Draft);

        var act = () => Delete(_w.Manager).Handle(new DeletePurchaseRequestCommand(pr.Id), default);

        await act.Should().ThrowAsync<NotFoundException>();
        _w.Db.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task An_unknown_request_is_a_404()
    {
        var act = () => Submit(_w.Requester).Handle(new SubmitPurchaseRequestCommand(Guid.NewGuid()), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}

public class DecidePurchaseRequestTests
{
    private readonly PurchasingWorld _w = new();

    private ApprovePurchaseRequestCommandHandler Approve(Guid? user) => new(_w.Requests, _w.Db, _w.As(user), _w.Clock);
    private RejectPurchaseRequestCommandHandler Reject(Guid? user) => new(_w.Requests, _w.Db, _w.As(user), _w.Clock);

    [Fact]
    public async Task A_manager_approves_a_pending_request()
    {
        var pr = _w.Existing();

        var dto = await Approve(_w.Manager).Handle(new ApprovePurchaseRequestCommand(pr.Id), default);

        dto.Status.Should().Be("Approved");
        dto.ApprovedByUserId.Should().Be(_w.Manager);
        dto.ApprovedAtUtc.Should().Be(_w.Clock.Now);
        pr.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestApproved>();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task The_requester_cannot_approve_their_own_request_and_nothing_is_saved()
    {
        var pr = _w.Existing();

        var act = () => Approve(_w.Requester).Handle(new ApprovePurchaseRequestCommand(pr.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_SELF_APPROVAL");
        pr.Status.Should().Be(PurchaseRequestStatus.PendingApproval);
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task A_second_approval_after_the_first_is_a_422_not_pending()
    {
        var pr = _w.Existing();
        await Approve(_w.Manager).Handle(new ApprovePurchaseRequestCommand(pr.Id), default);

        var act = () => Approve(Guid.NewGuid()).Handle(new ApprovePurchaseRequestCommand(pr.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_NOT_PENDING");
    }

    [Fact]
    public async Task Two_managers_at_the_same_instant_the_loser_gets_the_concurrency_conflict()
    {
        var pr = _w.Existing();
        _w.Db.ConflictOnNextSave = true;                // the database refused the UPDATE: RowVersion changed under us

        var act = () => Approve(_w.Manager).Handle(new ApprovePurchaseRequestCommand(pr.Id), default);

        await act.Should().ThrowAsync<ConcurrencyConflictException>();
    }

    [Fact]
    public async Task A_draft_cannot_be_decided_and_is_invisible_to_the_approver()
    {
        var draft = _w.Existing(PurchaseRequestStatus.Draft);

        var act = () => Approve(_w.Manager).Handle(new ApprovePurchaseRequestCommand(draft.Id), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Approving_needs_a_signed_in_user()
    {
        var pr = _w.Existing();

        await FluentActions.Invoking(() => Approve(null).Handle(new ApprovePurchaseRequestCommand(pr.Id), default)).Should().ThrowAsync<UnauthorizedException>();
    }

    [Fact]
    public async Task Rejecting_records_the_reason()
    {
        var pr = _w.Existing();

        var dto = await Reject(_w.Manager).Handle(new RejectPurchaseRequestCommand(pr.Id, "Over budget"), default);

        dto.Status.Should().Be("Rejected");
        dto.RejectionReason.Should().Be("Over budget");
        dto.ApprovedByUserId.Should().BeNull();
        pr.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestRejected>().Which.RejectedByUserId.Should().Be(_w.Manager);
    }

    [Fact]
    public async Task The_requester_cannot_reject_their_own_request()
    {
        var pr = _w.Existing();

        var act = () => Reject(_w.Requester).Handle(new RejectPurchaseRequestCommand(pr.Id, "never mind"), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_SELF_APPROVAL");
    }

    [Fact]
    public async Task A_rejected_request_cannot_be_approved_afterwards()
    {
        var pr = _w.Existing();
        await Reject(_w.Manager).Handle(new RejectPurchaseRequestCommand(pr.Id, "no"), default);

        var act = () => Approve(_w.Manager).Handle(new ApprovePurchaseRequestCommand(pr.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PR_NOT_PENDING");
    }
}