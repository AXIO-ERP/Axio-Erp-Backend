using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Domain.UnitTests.Purchasing;

public class PurchaseRequestTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Requester = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();

    private static PurchaseRequestLineInput Line(int qty = 10, decimal cost = 2.5m) => new(Guid.NewGuid(), qty, cost);

    private static PurchaseRequest Draft(params PurchaseRequestLineInput[] lines) =>
        PurchaseRequest.CreateDraft("PR-000001", Requester, Now, lines.Length == 0 ? [Line()] : lines);

    private static PurchaseRequest Pending()
    {
        var pr = Draft();
        pr.Submit(Now);
        pr.ClearDomainEvents();
        return pr;
    }

    private static string CodeOf(Action act) => act.Should().Throw<DomainException>().Which.Code;

    // ── creating a draft ───────────────────────────────────────────────

    [Fact]
    public void A_new_request_is_a_draft_owned_by_the_requester_and_says_nothing_yet()
    {
        var pr = Draft(Line(10, 2.5m), Line(4, 10m));

        pr.Status.Should().Be(PurchaseRequestStatus.Draft);
        pr.RequestNumber.Should().Be("PR-000001");
        pr.RequestedByUserId.Should().Be(Requester);
        pr.ApprovedByUserId.Should().BeNull();
        pr.Lines.Should().HaveCount(2);
        pr.EstimatedTotal.Should().Be(10 * 2.5m + 4 * 10m);
        pr.DomainEvents.Should().BeEmpty("nobody needs to hear about a draft");
    }

    [Fact]
    public void The_number_and_requester_are_required()
    {
        CodeOf(() => PurchaseRequest.CreateDraft(" ", Requester, Now, [Line()])).Should().Be("PR_NUMBER_INVALID");
        CodeOf(() => PurchaseRequest.CreateDraft(new string('x', 51), Requester, Now, [Line()])).Should().Be("PR_NUMBER_INVALID");
        CodeOf(() => PurchaseRequest.CreateDraft("PR-1", Guid.Empty, Now, [Line()])).Should().Be("PR_REQUESTER_REQUIRED");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_line_must_ask_for_at_least_one_unit(int qty) =>
        CodeOf(() => Draft(Line(qty))).Should().Be("PR_LINE_QUANTITY_INVALID");

    [Fact]
    public void A_line_cannot_have_a_negative_estimated_cost() =>
        CodeOf(() => Draft(Line(1, -1m))).Should().Be("MONEY_NEGATIVE");

    [Fact]
    public void A_product_appears_only_once()
    {
        var product = Guid.NewGuid();

        CodeOf(() => Draft(new(product, 1, 1m), new(product, 2, 1m))).Should().Be("PR_DUPLICATE_PRODUCT");
    }

    [Fact]
    public void A_request_has_at_most_200_lines()
    {
        var many = Enumerable.Range(0, 200).Select(_ => Line(1, 1m)).ToArray();
        Draft(many).Lines.Should().HaveCount(200);

        CodeOf(() => Draft(many.Append(Line()).ToArray())).Should().Be("PR_TOO_MANY_LINES");
    }

    // ── editing a draft ────────────────────────────────────────────────

    [Fact]
    public void A_draft_can_be_edited_by_sending_the_new_list()
    {
        var pr = Draft(Line());
        var replacement = Line(7, 3m);

        pr.ReplaceLines([replacement], Now.AddHours(1));

        pr.Lines.Should().ContainSingle().Which.ProductId.Should().Be(replacement.ProductId);
        pr.ModifiedAtUtc.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public void A_bad_edit_leaves_the_old_lines_untouched()
    {
        var pr = Draft(Line(5, 1m));
        var original = pr.Lines.Single().Id;

        CodeOf(() => pr.ReplaceLines([Line(0)], Now)).Should().Be("PR_LINE_QUANTITY_INVALID");

        pr.Lines.Should().ContainSingle().Which.Id.Should().Be(original);
    }

    [Fact]
    public void Only_a_draft_can_be_edited() =>
        CodeOf(() => Pending().ReplaceLines([Line()], Now)).Should().Be("PR_NOT_DRAFT");

    // ── submitting ─────────────────────────────────────────────────────

    [Fact]
    public void Submitting_moves_the_request_to_pending_and_announces_it()
    {
        var pr = Draft(Line(10, 2.5m), Line(4, 10m));

        pr.Submit(Now.AddMinutes(5));

        pr.Status.Should().Be(PurchaseRequestStatus.PendingApproval);
        pr.ModifiedAtUtc.Should().Be(Now.AddMinutes(5));
        var e = pr.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestSubmitted>().Which;
        e.PurchaseRequestId.Should().Be(pr.Id);
        e.RequestNumber.Should().Be("PR-000001");
        e.RequestedByUserId.Should().Be(Requester);
        e.LineCount.Should().Be(2);
        e.EstimatedTotal.Should().Be(65m);
    }

    [Fact]
    public void An_empty_draft_cannot_be_submitted()
    {
        var pr = PurchaseRequest.CreateDraft("PR-2", Requester, Now, []);

        CodeOf(() => pr.Submit(Now)).Should().Be("PR_NO_LINES");
        pr.Status.Should().Be(PurchaseRequestStatus.Draft);
    }

    [Fact]
    public void A_request_is_submitted_only_once() =>
        CodeOf(() => Pending().Submit(Now)).Should().Be("PR_NOT_DRAFT");

    // ── approving ──────────────────────────────────────────────────────

    [Fact]
    public void A_different_person_can_approve_a_pending_request()
    {
        var pr = Pending();

        pr.Approve(Manager, Now.AddHours(2));

        pr.Status.Should().Be(PurchaseRequestStatus.Approved);
        pr.ApprovedByUserId.Should().Be(Manager);
        pr.ApprovedAtUtc.Should().Be(Now.AddHours(2));
        var e = pr.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestApproved>().Which;
        e.ApprovedByUserId.Should().Be(Manager);
        e.RequestedByUserId.Should().Be(Requester);
        e.ApprovedAtUtc.Should().Be(Now.AddHours(2));
    }

    [Fact]
    public void Nobody_approves_their_own_request()
    {
        var pr = Pending();

        CodeOf(() => pr.Approve(Requester, Now)).Should().Be("PR_SELF_APPROVAL");

        pr.Status.Should().Be(PurchaseRequestStatus.PendingApproval, "a refused decision changes nothing");
        pr.ApprovedByUserId.Should().BeNull();
        pr.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_draft_cannot_be_approved_it_has_to_be_submitted_first() =>
        CodeOf(() => Draft().Approve(Manager, Now)).Should().Be("PR_NOT_PENDING");

    [Fact]
    public void A_decided_request_cannot_be_decided_again()
    {
        var approved = Pending();
        approved.Approve(Manager, Now);
        CodeOf(() => approved.Approve(Guid.NewGuid(), Now)).Should().Be("PR_NOT_PENDING");
        CodeOf(() => approved.Reject(Guid.NewGuid(), "late", Now)).Should().Be("PR_NOT_PENDING");

        var rejected = Pending();
        rejected.Reject(Manager, "too expensive", Now);
        CodeOf(() => rejected.Approve(Guid.NewGuid(), Now)).Should().Be("PR_NOT_PENDING");
    }

    // ── rejecting ──────────────────────────────────────────────────────

    [Fact]
    public void Rejecting_records_the_reason_and_names_who_decided_in_the_event()
    {
        var pr = Pending();

        pr.Reject(Manager, "  Over budget for this quarter  ", Now.AddHours(3));

        pr.Status.Should().Be(PurchaseRequestStatus.Rejected);
        pr.RejectionReason.Should().Be("Over budget for this quarter");
        pr.ApprovedByUserId.Should().BeNull("Schema v2 has no RejectedBy column: the event and the audit row carry who rejected");
        var e = pr.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseRequestRejected>().Which;
        e.RejectedByUserId.Should().Be(Manager);
        e.Reason.Should().Be("Over budget for this quarter");
        e.RejectedAtUtc.Should().Be(Now.AddHours(3));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_rejection_needs_a_reason(string? reason) =>
        CodeOf(() => Pending().Reject(Manager, reason!, Now)).Should().Be("PR_REASON_REQUIRED");

    [Fact]
    public void A_reason_has_at_most_500_characters()
    {
        Pending().Reject(Manager, new string('r', 500), Now);

        CodeOf(() => Pending().Reject(Manager, new string('r', 501), Now)).Should().Be("PR_REASON_TOO_LONG");
    }

    [Fact]
    public void Nobody_rejects_their_own_request_either() =>
        CodeOf(() => Pending().Reject(Requester, "changed my mind", Now)).Should().Be("PR_SELF_APPROVAL");

    [Fact]
    public void Every_event_has_its_own_id()
    {
        var pr = Draft();
        pr.Submit(Now);
        pr.Approve(Manager, Now);

        pr.DomainEvents.Select(e => e.EventId).Should().OnlyHaveUniqueItems();
    }
}