using Nexora.Domain.Common;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Domain.Purchasing;

/// <summary>Schema v2: tinyint, 0=Draft, 1=PendingApproval, 2=Approved, 3=Rejected. Design 8.1 draws the same four states.</summary>
public enum PurchaseRequestStatus : byte
{
    Draft = 0,
    PendingApproval = 1,
    Approved = 2,
    Rejected = 3
}

/// <summary>What the caller wants on a line. A plain input type: the aggregate builds the real line.</summary>
public sealed record PurchaseRequestLineInput(Guid ProductId, int Quantity, decimal EstimatedUnitCost);

public sealed class PurchaseRequestLine : Entity<Guid>
{
    private PurchaseRequestLine() { EstimatedUnitCost = null!; }           // EF Core only

    internal PurchaseRequestLine(Guid purchaseRequestId, PurchaseRequestLineInput input) : base(SequentialGuid.New())
    {
        if (input.Quantity <= 0)
            throw new DomainException("PR_LINE_QUANTITY_INVALID", "A line must ask for at least one unit.");   // Schema v2: CHECK (Quantity > 0)

        PurchaseRequestId = purchaseRequestId;
        ProductId = input.ProductId;
        Quantity = input.Quantity;
        EstimatedUnitCost = Money.Create(input.EstimatedUnitCost);
    }

    public Guid PurchaseRequestId { get; private set; }
    public Guid ProductId { get; private set; }
    public int Quantity { get; private set; }
    public Money EstimatedUnitCost { get; private set; }

    public decimal EstimatedTotal => Quantity * EstimatedUnitCost.Amount;
}

/// <summary>
/// Design 8: Draft → PendingApproval → Approved | Rejected. The first step of the Purchasing workflow.
/// The rules that cannot be bypassed live HERE, not in a handler: only a pending request can be decided, and the person
/// who asked can never be the person who decides (segregation of duties, design 8.2). RowVersion (set up in Infrastructure)
/// makes two managers who click "approve" in the same instant end with one success and one 409.
/// </summary>
public sealed class PurchaseRequest : AggregateRoot<Guid>, IAuditedEntity
{
    public const int MaxLines = 200;                                       // 🟧 same ceiling Week 3 uses for adjustments and transfers
    public const int RequestNumberMaxLength = 50;
    public const int ReasonMaxLength = 500;                                // Schema v2: RejectionReason nvarchar(500)

    private readonly List<PurchaseRequestLine> _lines = [];

    private PurchaseRequest() { RequestNumber = null!; }                   // EF Core only

    private PurchaseRequest(Guid id) : base(id) { RequestNumber = null!; }

    public Guid? CompanyId { get; private set; }                            // reserved (A-1); never filtered
    public string RequestNumber { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public PurchaseRequestStatus Status { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public DateTime? ApprovedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ModifiedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];                    // Schema v2: "Prevents double approval (409)"
    public IReadOnlyList<PurchaseRequestLine> Lines => _lines;

    public decimal EstimatedTotal => _lines.Sum(l => l.EstimatedTotal);

    /// <summary>A new request always starts as a Draft: its owner can still edit it and nobody else has to look at it.</summary>
    public static PurchaseRequest CreateDraft(string requestNumber, Guid requestedByUserId, DateTime nowUtc,
        IReadOnlyCollection<PurchaseRequestLineInput> lines)
    {
        if (string.IsNullOrWhiteSpace(requestNumber) || requestNumber.Length > RequestNumberMaxLength)
            throw new DomainException("PR_NUMBER_INVALID", "A purchase request needs a request number.");
        if (requestedByUserId == Guid.Empty)
            throw new DomainException("PR_REQUESTER_REQUIRED", "A purchase request needs a requester.");

        var request = new PurchaseRequest(SequentialGuid.New())
        {
            RequestNumber = requestNumber,
            RequestedByUserId = requestedByUserId,
            Status = PurchaseRequestStatus.Draft,
            CreatedAtUtc = nowUtc
        };
        request.SetLines(lines);
        return request;
    }

    /// <summary>Replace the whole content of a draft (edit = send the new list). Only a Draft can change.</summary>
    public void ReplaceLines(IReadOnlyCollection<PurchaseRequestLineInput> lines, DateTime nowUtc)
    {
        EnsureStatus(PurchaseRequestStatus.Draft, "PR_NOT_DRAFT", "Only a draft purchase request can be edited.");
        SetLines(lines);
        ModifiedAtUtc = nowUtc;
    }

    /// <summary>Draft → PendingApproval. Announces the request to whoever approves (design 8.3: "notify the Purchasing Manager").</summary>
    public void Submit(DateTime nowUtc)
    {
        EnsureStatus(PurchaseRequestStatus.Draft, "PR_NOT_DRAFT", "Only a draft purchase request can be submitted.");
        if (_lines.Count == 0)
            throw new DomainException("PR_NO_LINES", "A purchase request needs at least one line before it is submitted.");

        Status = PurchaseRequestStatus.PendingApproval;
        ModifiedAtUtc = nowUtc;
        Raise(new PurchaseRequestSubmitted(Id, RequestNumber, RequestedByUserId, _lines.Count, EstimatedTotal));
    }

    /// <summary>PendingApproval → Approved. The approver must not be the requester (design 8.2).</summary>
    public void Approve(Guid approverUserId, DateTime nowUtc)
    {
        EnsureCanBeDecidedBy(approverUserId);

        Status = PurchaseRequestStatus.Approved;
        ApprovedByUserId = approverUserId;
        ApprovedAtUtc = nowUtc;
        ModifiedAtUtc = nowUtc;
        Raise(new PurchaseRequestApproved(Id, RequestNumber, RequestedByUserId, approverUserId, nowUtc));
    }

    /// <summary>
    /// PendingApproval → Rejected, with a reason the requester will read. 🟧 Schema v2 has no RejectedBy column, so the
    /// rejecting user is recorded in the event and in the audit row, not on the row itself; ApprovedByUserId stays null.
    /// </summary>
    public void Reject(Guid approverUserId, string reason, DateTime nowUtc)
    {
        EnsureCanBeDecidedBy(approverUserId);

        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException("PR_REASON_REQUIRED", "A rejection needs a reason, so the requester knows what to change.");
        if (trimmed.Length > ReasonMaxLength)
            throw new DomainException("PR_REASON_TOO_LONG", $"A rejection reason has at most {ReasonMaxLength} characters.");

        Status = PurchaseRequestStatus.Rejected;
        RejectionReason = trimmed;
        ModifiedAtUtc = nowUtc;
        Raise(new PurchaseRequestRejected(Id, RequestNumber, RequestedByUserId, approverUserId, trimmed, nowUtc));
    }

    private void EnsureCanBeDecidedBy(Guid approverUserId)
    {
        EnsureStatus(PurchaseRequestStatus.PendingApproval, "PR_NOT_PENDING", "Only a request that is waiting for approval can be approved or rejected.");

        // The database repeats this rule as a CHECK constraint (Schema v2). Two walls: this one gives the friendly answer.
        if (approverUserId == RequestedByUserId)
            throw new DomainException("PR_SELF_APPROVAL", "You cannot decide on your own purchase request.");
    }

    private void EnsureStatus(PurchaseRequestStatus expected, string code, string message)
    {
        if (Status != expected) throw new DomainException(code, message);
    }

    private void SetLines(IReadOnlyCollection<PurchaseRequestLineInput> inputs)
    {
        if (inputs.Count > MaxLines)
            throw new DomainException("PR_TOO_MANY_LINES", $"A purchase request has at most {MaxLines} lines.");

        // 🟧 One line per product: "I need 10 and 5 more of the same thing" is one line of 15, which keeps the later PO simple.
        var duplicate = inputs.GroupBy(i => i.ProductId).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new DomainException("PR_DUPLICATE_PRODUCT", "A product can appear only once on a purchase request: add the quantities together.");

        var lines = inputs.Select(i => new PurchaseRequestLine(Id, i)).ToList();   // build first: a bad line leaves the old lines intact
        _lines.Clear();
        _lines.AddRange(lines);
    }
}
