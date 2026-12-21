using Nexora.Domain.Common;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Domain.Purchasing;

/// <summary>Schema v2: tinyint, 0=Pending, 1=Paid, 2=Disputed. Design 8.1: Pending → Paid | Disputed.</summary>
public enum SupplierInvoiceStatus : byte
{
    Pending = 0,
    Paid = 1,
    Disputed = 2
}

/// <summary>Schema v2: tinyint, 0=Manual, 1=AiExtracted. Week 5 only records manual invoices; Week 9 adds the confirmed-extraction path.</summary>
public enum InvoiceSourceType : byte
{
    Manual = 0,
    AiExtracted = 1
}

/// <summary>One invoice line as the supplier printed it. The product is optional: a line the supplier describes in its own words may match nothing.</summary>
public sealed record SupplierInvoiceLineInput(Guid? ProductId, string Description, int Quantity, decimal UnitPrice, decimal TaxRate);

public sealed class SupplierInvoiceLine : Entity<Guid>
{
    public const int DescriptionMaxLength = 300;

    private SupplierInvoiceLine() { Description = null!; UnitPrice = null!; }   // EF Core only

    internal SupplierInvoiceLine(Guid supplierInvoiceId, SupplierInvoiceLineInput input) : base(SequentialGuid.New())
    {
        var description = input.Description?.Trim();
        if (string.IsNullOrEmpty(description) || description.Length > DescriptionMaxLength)
            throw new DomainException("INVOICE_LINE_DESCRIPTION_INVALID", $"An invoice line needs a description of at most {DescriptionMaxLength} characters.");
        if (input.Quantity <= 0)
            throw new DomainException("INVOICE_LINE_QUANTITY_INVALID", "An invoice line must be for at least one unit.");
        if (input.TaxRate < 0 || input.TaxRate > 100 || decimal.Round(input.TaxRate, 2) != input.TaxRate)
            throw new DomainException("INVOICE_LINE_TAXRATE_INVALID", "A tax rate is a percentage between 0 and 100 with at most 2 decimal places.");   // Schema v2: decimal(5,2)

        SupplierInvoiceId = supplierInvoiceId;
        ProductId = input.ProductId;
        Description = description;
        Quantity = input.Quantity;
        UnitPrice = Money.Create(input.UnitPrice);
        TaxRate = input.TaxRate;
    }

    public Guid SupplierInvoiceId { get; private set; }
    public Guid? ProductId { get; private set; }
    public string Description { get; private set; }
    public int Quantity { get; private set; }
    public Money UnitPrice { get; private set; }
    public decimal TaxRate { get; private set; }

    public decimal LineTotal => Quantity * UnitPrice.Amount;
}

/// <summary>
/// Design 8.1 and 8.2: the supplier's bill for a purchase order. It can only be recorded once goods have been received against the
/// order, it always belongs to the order's supplier (the caller never names one), and its figures must add up: the lines plus the tax
/// are exactly the grand total (Schema v2: "Totals must reconcile"). Pending → Paid | Disputed afterwards, and no further.
/// </summary>
public sealed class SupplierInvoice : AggregateRoot<Guid>, IAuditedEntity
{
    public const int InvoiceNumberMaxLength = 50;
    public const int MaxLines = PurchaseOrder.MaxLines;

    private readonly List<SupplierInvoiceLine> _lines = [];

    private SupplierInvoice() { InvoiceNumber = null!; CurrencyCode = null!; TaxAmount = null!; Amount = null!; }   // EF Core only

    private SupplierInvoice(Guid id) : base(id) { InvoiceNumber = null!; CurrencyCode = null!; TaxAmount = null!; Amount = null!; }

    public Guid? CompanyId { get; private set; }                            // reserved (A-1); never filtered
    public Guid PurchaseOrderId { get; private set; }
    public Guid SupplierId { get; private set; }
    public string InvoiceNumber { get; private set; }
    public DateOnly InvoiceDate { get; private set; }
    public Money TaxAmount { get; private set; }
    public Money Amount { get; private set; }                               // grand total, tax included
    public string CurrencyCode { get; private set; }
    public SupplierInvoiceStatus Status { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public DateTime? PaidAtUtc { get; private set; }
    public InvoiceSourceType SourceType { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public IReadOnlyList<SupplierInvoiceLine> Lines => _lines;

    /// <summary>
    /// Records a manual invoice against a purchase order. 🟧 Design 8.2 also asks for an "amount reasonableness check (feeds Anomaly
    /// Detection)" without saying what is reasonable. Inventing a threshold would invent a business rule, so Week 5 records the facts
    /// (the invoice total and the value received so far travel in the event) and Week 10's detector decides.
    /// </summary>
    public static SupplierInvoice Record(PurchaseOrder order, string invoiceNumber, DateOnly invoiceDate, DateOnly? dueDate,
        decimal taxAmount, decimal amount, IReadOnlyCollection<SupplierInvoiceLineInput> lines, Guid recordedByUserId, DateTime nowUtc)
    {
        if (!order.HasReceivedGoods)
            throw new DomainException("INVOICE_NO_RECEIPT", "A supplier invoice can only be recorded after goods have been received against the purchase order.");

        var number = invoiceNumber?.Trim();
        if (string.IsNullOrEmpty(number) || number.Length > InvoiceNumberMaxLength)
            throw new DomainException("INVOICE_NUMBER_INVALID", $"An invoice needs the supplier's invoice number, at most {InvoiceNumberMaxLength} characters.");
        if (recordedByUserId == Guid.Empty)
            throw new DomainException("INVOICE_RECORDER_REQUIRED", "An invoice needs the person who recorded it.");
        if (dueDate is { } due && due < invoiceDate)
            throw new DomainException("INVOICE_DUE_BEFORE_DATE", "The due date cannot be before the invoice date.");
        if (lines.Count == 0)
            throw new DomainException("INVOICE_NO_LINES", "An invoice needs at least one line.");
        if (lines.Count > MaxLines)
            throw new DomainException("INVOICE_TOO_MANY_LINES", $"An invoice has at most {MaxLines} lines.");

        var tax = Money.Create(taxAmount);
        var total = Money.Create(amount);

        var invoice = new SupplierInvoice(SequentialGuid.New())
        {
            PurchaseOrderId = order.Id,
            SupplierId = order.SupplierId,                                  // never read from the caller: an invoice for supplier A cannot be filed against B's order
            InvoiceNumber = number,
            InvoiceDate = invoiceDate,
            DueDate = dueDate,
            TaxAmount = tax,
            Amount = total,
            CurrencyCode = order.CurrencyCode,
            Status = SupplierInvoiceStatus.Pending,
            SourceType = InvoiceSourceType.Manual,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = recordedByUserId
        };

        var built = lines.Select(l => new SupplierInvoiceLine(invoice.Id, l)).ToList();

        // Schema v2: "sum(lines) + tax = Amount". Exact decimal arithmetic: every figure has at most 4 decimal places, so there is no rounding to argue about.
        var linesTotal = built.Sum(l => l.LineTotal);
        if (linesTotal + tax.Amount != total.Amount)
            throw new DomainException("INVOICE_TOTAL_MISMATCH",
                $"The lines add up to {linesTotal} and the tax is {tax.Amount}, which makes {linesTotal + tax.Amount}; the invoice total says {total.Amount}.");

        invoice._lines.AddRange(built);
        invoice.Raise(new SupplierInvoiceRecorded(invoice.Id, number, order.Id, order.PoNumber, order.SupplierId, total.Amount, tax.Amount,
            invoice.CurrencyCode, invoiceDate, dueDate, order.ReceivedValue, recordedByUserId));
        return invoice;
    }

    /// <summary>Pending → Paid.</summary>
    public void MarkPaid(DateTime nowUtc)
    {
        EnsurePending("pay");
        Status = SupplierInvoiceStatus.Paid;
        PaidAtUtc = nowUtc;
    }

    /// <summary>Pending → Disputed. Design 8.1 draws no way back from Disputed, so there is none.</summary>
    public void Dispute()
    {
        EnsurePending("dispute");
        Status = SupplierInvoiceStatus.Disputed;
    }

    private void EnsurePending(string action)
    {
        if (Status != SupplierInvoiceStatus.Pending)
            throw new DomainException("INVOICE_NOT_PENDING", $"Only a pending invoice can be {(action == "pay" ? "paid" : "disputed")}; this one is {Status}.");
    }
}
