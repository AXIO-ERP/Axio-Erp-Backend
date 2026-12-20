using Nexora.Domain.Common;

namespace Nexora.Domain.Purchasing;

/// <summary>
/// What the warehouse says arrived on ONE line of the purchase order. A batch-tracked product names its batch; a serial-tracked
/// product lists one serial number per unit. Whether the product REALLY needs a batch or serials is Inventory's rule (design 7.4):
/// the stock service enforces it when the stock is booked, so Purchasing does not read Inventory's product to find out.
/// </summary>
public sealed record GoodsReceiptLineInput(Guid PurchaseOrderLineId, int Quantity, Guid? BatchId = null, IReadOnlyList<Guid>? SerialNumberIds = null);

/// <summary>Schema v2 purchasing.GoodsReceiptLineSerials: one row per serial number (v1 had a single column that could hold only one).</summary>
public sealed class GoodsReceiptLineSerial
{
    private GoodsReceiptLineSerial() { }                                   // EF Core only

    internal GoodsReceiptLineSerial(Guid goodsReceiptLineId, Guid serialNumberId)
    {
        GoodsReceiptLineId = goodsReceiptLineId;
        SerialNumberId = serialNumberId;
    }

    public Guid GoodsReceiptLineId { get; private set; }
    public Guid SerialNumberId { get; private set; }
}

public sealed class GoodsReceiptLine : Entity<Guid>
{
    private readonly List<GoodsReceiptLineSerial> _serials = [];

    private GoodsReceiptLine() { }                                         // EF Core only

    internal GoodsReceiptLine(Guid goodsReceiptId, GoodsReceiptLineInput input) : base(SequentialGuid.New())
    {
        if (input.Quantity <= 0)
            throw new DomainException("GR_LINE_QUANTITY_INVALID", "A receipt line must receive at least one unit.");   // Schema v2: CHECK (QuantityReceived > 0)

        var serials = input.SerialNumberIds ?? [];
        if (serials.Any(s => s == Guid.Empty))
            throw new DomainException("GR_SERIAL_INVALID", "A serial number id cannot be empty.");
        if (serials.Distinct().Count() != serials.Count)
            throw new DomainException("GR_SERIAL_DUPLICATE", "The same serial number is listed twice on one receipt line.");
        if (serials.Count > 0 && serials.Count != input.Quantity)
            throw new DomainException("GR_SERIALS_MISMATCH", $"The line receives {input.Quantity} unit(s) but lists {serials.Count} serial number(s): one serial number per unit.");

        GoodsReceiptId = goodsReceiptId;
        PurchaseOrderLineId = input.PurchaseOrderLineId;
        QuantityReceived = input.Quantity;
        BatchId = input.BatchId;
        _serials.AddRange(serials.Select(s => new GoodsReceiptLineSerial(Id, s)));
    }

    public Guid GoodsReceiptId { get; private set; }
    public Guid PurchaseOrderLineId { get; private set; }
    public int QuantityReceived { get; private set; }
    public Guid? BatchId { get; private set; }

    /// <summary>The rows behind <see cref="SerialNumberIds"/>: the navigation EF maps to purchasing.GoodsReceiptLineSerials.</summary>
    public IReadOnlyList<GoodsReceiptLineSerial> Serials => _serials;

    public IReadOnlyList<Guid> SerialNumberIds => _serials.Select(s => s.SerialNumberId).ToList();
}

/// <summary>
/// The document that says "these goods arrived, on this day, in this warehouse, received by this person" (design 7.3, 8.3).
/// It is immutable: there is no method that changes it, and the only way to create one is <see cref="PurchaseOrder.Receive"/>, so a
/// receipt cannot exist without the order that received it and the order's quantities moving with it. A mistake is corrected by
/// a stock adjustment (Week 3), never by editing a receipt.
/// </summary>
public sealed class GoodsReceipt : Entity<Guid>, IAuditedEntity
{
    public const int ReceiptNumberMaxLength = 50;

    private readonly List<GoodsReceiptLine> _lines = [];

    private GoodsReceipt() { ReceiptNumber = null!; }                      // EF Core only

    private GoodsReceipt(Guid id) : base(id) { ReceiptNumber = null!; }

    public Guid? CompanyId { get; private set; }                            // reserved (A-1); never filtered
    public string ReceiptNumber { get; private set; }
    public Guid PurchaseOrderId { get; private set; }
    public Guid ReceivedByUserId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public DateTime ReceivedAtUtc { get; private set; }
    public IReadOnlyList<GoodsReceiptLine> Lines => _lines;

    public int TotalQuantity => _lines.Sum(l => l.QuantityReceived);

    internal static GoodsReceipt Create(string receiptNumber, Guid purchaseOrderId, Guid warehouseId, Guid receivedByUserId,
        DateTime nowUtc, IReadOnlyCollection<GoodsReceiptLineInput> lines)
    {
        if (string.IsNullOrWhiteSpace(receiptNumber) || receiptNumber.Length > ReceiptNumberMaxLength)
            throw new DomainException("GR_NUMBER_INVALID", "A goods receipt needs a receipt number.");
        if (warehouseId == Guid.Empty)
            throw new DomainException("GR_WAREHOUSE_REQUIRED", "A goods receipt needs the warehouse the goods arrived in.");
        if (receivedByUserId == Guid.Empty)
            throw new DomainException("GR_RECEIVER_REQUIRED", "A goods receipt needs the person who received the goods.");
        if (lines.Count == 0)
            throw new DomainException("GR_NO_LINES", "A goods receipt needs at least one line.");
        if (lines.Count > PurchaseOrder.MaxLines)
            throw new DomainException("GR_TOO_MANY_LINES", $"A goods receipt has at most {PurchaseOrder.MaxLines} lines.");

        var receipt = new GoodsReceipt(SequentialGuid.New())
        {
            ReceiptNumber = receiptNumber,
            PurchaseOrderId = purchaseOrderId,
            WarehouseId = warehouseId,
            ReceivedByUserId = receivedByUserId,
            ReceivedAtUtc = nowUtc
        };

        // Build every line first: one bad line throws before anything is attached.
        var built = lines.Select(l => new GoodsReceiptLine(receipt.Id, l)).ToList();

        // A physical unit can arrive only once, so the same serial number cannot appear on two lines either.
        var allSerials = built.SelectMany(l => l.SerialNumberIds).ToList();
        if (allSerials.Distinct().Count() != allSerials.Count)
            throw new DomainException("GR_SERIAL_DUPLICATE", "The same serial number is listed twice on one goods receipt.");

        receipt._lines.AddRange(built);
        return receipt;
    }
}
