using Nexora.Domain.Common;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Domain.Purchasing;

/// <summary>Schema v2: tinyint, 0=Issued, 1=PartiallyReceived, 2=FullyReceived, 3=Cancelled. Design 8.1 draws the same four states.</summary>
public enum PurchaseOrderStatus : byte
{
    Issued = 0,
    PartiallyReceived = 1,
    FullyReceived = 2,
    Cancelled = 3
}

/// <summary>
/// What the person creating the order may say about ONE product of the approved request: a price different from the estimate,
/// and whether the supplier may deliver more than ordered (Schema v2 <c>AllowOverReceipt</c>). Everything else is copied from the request.
/// </summary>
public sealed record PurchaseOrderLineTerms(Guid ProductId, decimal? UnitPrice, bool AllowOverReceipt = false);

public sealed class PurchaseOrderLine : Entity<Guid>
{
    private PurchaseOrderLine() { UnitPrice = null!; }                     // EF Core only

    internal PurchaseOrderLine(Guid purchaseOrderId, Guid productId, int quantityOrdered, Money unitPrice, bool allowOverReceipt) : base(SequentialGuid.New())
    {
        if (quantityOrdered <= 0)
            throw new DomainException("PO_LINE_QUANTITY_INVALID", "A purchase order line must order at least one unit.");   // Schema v2: CHECK (QuantityOrdered > 0)

        PurchaseOrderId = purchaseOrderId;
        ProductId = productId;
        QuantityOrdered = quantityOrdered;
        UnitPrice = unitPrice;
        AllowOverReceipt = allowOverReceipt;
    }

    public Guid PurchaseOrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public int QuantityOrdered { get; private set; }
    public int QuantityReceived { get; private set; }
    public bool AllowOverReceipt { get; private set; }
    public Money UnitPrice { get; private set; }

    public decimal LineTotal => QuantityOrdered * UnitPrice.Amount;
    public decimal ReceivedValue => QuantityReceived * UnitPrice.Amount;
    public int QuantityOutstanding => Math.Max(0, QuantityOrdered - QuantityReceived);

    /// <summary>Received at least what was ordered. With over-receipt allowed this can be true with MORE received than ordered.</summary>
    public bool IsComplete => QuantityReceived >= QuantityOrdered;

    /// <summary>Design 8.2: "received qty ≤ ordered − already received", unless the line carries the over-receipt flag.</summary>
    internal void EnsureCanReceive(int quantity)
    {
        if ((long)QuantityReceived + quantity > int.MaxValue)
            throw new DomainException("GR_QUANTITY_TOO_LARGE", "The received quantity is too large.");

        if (!AllowOverReceipt && QuantityReceived + quantity > QuantityOrdered)
            throw new DomainException("GR_EXCEEDS_ORDERED",
                $"Only {QuantityOutstanding} more unit(s) of this line can be received (ordered {QuantityOrdered}, already received {QuantityReceived}).");
    }

    internal void Receive(int quantity)
    {
        EnsureCanReceive(quantity);
        QuantityReceived += quantity;
    }
}

/// <summary>
/// Design 8: Issued → PartiallyReceived → FullyReceived | Cancelled. The second step of the Purchasing workflow, and the only way goods
/// reach a receipt: <see cref="Receive"/> checks the order's state, checks every quantity, moves the line totals and rolls the status up
/// in one place, so no handler can book goods against a cancelled order or past the ordered quantity. RowVersion (Infrastructure) makes
/// two warehouse clerks receiving the same order at the same instant end with one success and one retry (Schema v2: "must not over-receive").
/// </summary>
public sealed class PurchaseOrder : AggregateRoot<Guid>, IAuditedEntity
{
    public const int MaxLines = PurchaseRequest.MaxLines;                  // an order copies the lines of its request
    public const int PoNumberMaxLength = 50;
    public const string DefaultCurrency = "USD";                           // Schema v2 default; Nexora runs on one currency (design A-9)

    private readonly List<PurchaseOrderLine> _lines = [];

    private PurchaseOrder() { PoNumber = null!; CurrencyCode = null!; }    // EF Core only

    private PurchaseOrder(Guid id) : base(id) { PoNumber = null!; CurrencyCode = null!; }

    public Guid? CompanyId { get; private set; }                            // reserved (A-1); never filtered
    public string PoNumber { get; private set; }
    public Guid PurchaseRequestId { get; private set; }
    public Guid SupplierId { get; private set; }
    public PurchaseOrderStatus Status { get; private set; }
    public DateOnly OrderDate { get; private set; }
    public DateOnly? ExpectedDeliveryDate { get; private set; }
    public string CurrencyCode { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime? ModifiedAtUtc { get; private set; }
    public Guid? ModifiedByUserId { get; private set; }
    public byte[] RowVersion { get; private set; } = [];                    // Schema v2: "Two users receiving the same PO at once must not over-receive"
    public IReadOnlyList<PurchaseOrderLine> Lines => _lines;

    public decimal TotalAmount => _lines.Sum(l => l.LineTotal);
    public decimal ReceivedValue => _lines.Sum(l => l.ReceivedValue);

    /// <summary>"The PO must have at least one receipt" (design 8.2, supplier invoice): a receipt always receives at least one unit, so this is the same fact.</summary>
    public bool HasReceivedGoods => _lines.Any(l => l.QuantityReceived > 0);

    /// <summary>Still waiting for goods. A supplier with an open order cannot be deleted (🟧 Week 5), and an open order is the only kind that can receive.</summary>
    public bool IsOpen => Status is PurchaseOrderStatus.Issued or PurchaseOrderStatus.PartiallyReceived;

    /// <summary>
    /// Creates an Issued order from an APPROVED request and an ACTIVE supplier (design 8.2). The lines are the request's lines: same
    /// products, same quantities, price = the request's estimate unless <paramref name="terms"/> says otherwise. The domain event
    /// announces the order (design 8.3: notify the supplier contact).
    /// </summary>
    public static PurchaseOrder Issue(string poNumber, PurchaseRequest request, Supplier supplier, Guid createdByUserId, DateTime nowUtc,
        DateOnly? expectedDeliveryDate, IReadOnlyCollection<PurchaseOrderLineTerms>? terms)
    {
        if (string.IsNullOrWhiteSpace(poNumber) || poNumber.Length > PoNumberMaxLength)
            throw new DomainException("PO_NUMBER_INVALID", "A purchase order needs a PO number.");
        if (createdByUserId == Guid.Empty)
            throw new DomainException("PO_CREATOR_REQUIRED", "A purchase order needs the person who created it.");

        // The approval control of design 8.2, and the whole point of the mandatory link: no approved request, no order.
        if (request.Status != PurchaseRequestStatus.Approved)
            throw new DomainException("PO_REQUEST_NOT_APPROVED", "A purchase order can only be created from an approved purchase request.");

        if (supplier.IsDeleted || !supplier.IsActive)
            throw new DomainException("SUPPLIER_INACTIVE", "A purchase order can only be placed with an active supplier.");

        var orderDate = DateOnly.FromDateTime(nowUtc);
        if (expectedDeliveryDate is { } expected && expected < orderDate)
            throw new DomainException("PO_DELIVERY_BEFORE_ORDER", "The expected delivery date cannot be before the order date.");

        var termsByProduct = IndexTerms(request, terms);

        var order = new PurchaseOrder(SequentialGuid.New())
        {
            PoNumber = poNumber,
            PurchaseRequestId = request.Id,
            SupplierId = supplier.Id,
            Status = PurchaseOrderStatus.Issued,
            OrderDate = orderDate,
            ExpectedDeliveryDate = expectedDeliveryDate,
            CurrencyCode = DefaultCurrency,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = createdByUserId
        };

        // Build every line first: a bad price throws before anything is attached.
        var lines = request.Lines.Select(l =>
        {
            termsByProduct.TryGetValue(l.ProductId, out var t);
            var price = t?.UnitPrice is { } given ? Money.Create(given) : l.EstimatedUnitCost;
            return new PurchaseOrderLine(order.Id, l.ProductId, l.Quantity, price, t?.AllowOverReceipt ?? false);
        }).ToList();

        order._lines.AddRange(lines);
        order.Raise(new PurchaseOrderCreated(order.Id, poNumber, request.Id, supplier.Id, order.TotalAmount, lines.Count, createdByUserId, expectedDeliveryDate));
        return order;
    }

    /// <summary>
    /// Books a delivery: validates the whole receipt, moves each line's received quantity, rolls the order status up, and returns the
    /// receipt document. The caller (Application) then books the stock in the same transaction (design 7.3, 27.1). Nothing changes
    /// unless everything is valid.
    /// </summary>
    public GoodsReceipt Receive(string receiptNumber, Guid warehouseId, Guid receivedByUserId, DateTime nowUtc,
        IReadOnlyCollection<GoodsReceiptLineInput> inputs)
    {
        if (!IsOpen)
            throw new DomainException("PO_NOT_RECEIVABLE", $"Goods can only be received against an open purchase order; this one is {Status}.");

        // Validate everything, then change anything. The receipt validates its own lines; the order validates them against what is outstanding.
        var receipt = GoodsReceipt.Create(receiptNumber, Id, warehouseId, receivedByUserId, nowUtc, inputs);

        // Several receipt lines may point at the same order line (two batches of one product): their quantities add up before the check.
        var perOrderLine = inputs.GroupBy(i => i.PurchaseOrderLineId).Select(g =>
        {
            var line = _lines.FirstOrDefault(l => l.Id == g.Key)
                       ?? throw new DomainException("GR_LINE_NOT_ON_ORDER", $"Order line '{g.Key}' is not on purchase order {PoNumber}.");
            return (Line: line, Quantity: g.Sum(i => i.Quantity));
        }).ToList();

        foreach (var (line, quantity) in perOrderLine) line.EnsureCanReceive(quantity);

        foreach (var (line, quantity) in perOrderLine) line.Receive(quantity);

        // Roll-up (design 7.3): every line complete → FullyReceived, otherwise PartiallyReceived.
        Status = _lines.All(l => l.IsComplete) ? PurchaseOrderStatus.FullyReceived : PurchaseOrderStatus.PartiallyReceived;
        ModifiedAtUtc = nowUtc;                                             // the root row changes on EVERY receipt, so RowVersion guards every receipt
        ModifiedByUserId = receivedByUserId;

        var arrived = perOrderLine
            .GroupBy(x => x.Line.ProductId)
            .Select(g => new GoodsReceivedLine(g.Key, g.Sum(x => x.Quantity)))
            .ToList();

        Raise(new GoodsReceived(receipt.Id, receiptNumber, Id, PoNumber, warehouseId, receivedByUserId, nowUtc,
            Status == PurchaseOrderStatus.FullyReceived, arrived));

        return receipt;
    }

    /// <summary>
    /// Issued → Cancelled. 🟧 Design 8.1 draws a Cancelled state but no rule for reaching it. The safe rule: only an order that has
    /// received nothing can be cancelled (stock that already arrived has to be dealt with by an adjustment, not by an order status).
    /// </summary>
    public void Cancel(Guid cancelledByUserId, DateTime nowUtc)
    {
        if (Status != PurchaseOrderStatus.Issued || HasReceivedGoods)
            throw new DomainException("PO_NOT_CANCELLABLE", "Only an order that has not received any goods can be cancelled.");

        Status = PurchaseOrderStatus.Cancelled;
        ModifiedAtUtc = nowUtc;
        ModifiedByUserId = cancelledByUserId;
        Raise(new PurchaseOrderCancelled(Id, PoNumber, cancelledByUserId));
    }

    private static Dictionary<Guid, PurchaseOrderLineTerms> IndexTerms(PurchaseRequest request, IReadOnlyCollection<PurchaseOrderLineTerms>? terms)
    {
        var index = new Dictionary<Guid, PurchaseOrderLineTerms>();
        foreach (var t in terms ?? [])
        {
            if (request.Lines.All(l => l.ProductId != t.ProductId))
                throw new DomainException("PO_TERMS_UNKNOWN_PRODUCT", "Terms were given for a product that is not on the purchase request.");
            if (!index.TryAdd(t.ProductId, t))
                throw new DomainException("PO_TERMS_DUPLICATE_PRODUCT", "Terms were given twice for the same product.");
        }
        return index;
    }
}
