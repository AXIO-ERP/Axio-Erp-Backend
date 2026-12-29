using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

using static Nexora.Domain.UnitTests.Purchasing.OrderingSamples;

namespace Nexora.Domain.UnitTests.Purchasing;

/// <summary>The supplier's bill (design 8.2): it needs a receipt, it belongs to the order's supplier, its figures add up, and it can only be paid or disputed once.</summary>
public class SupplierInvoiceTests
{
    private static readonly DateOnly InvoiceDay = new(2026, 11, 12);

    private static SupplierInvoiceLineInput Line(int qty = 10, decimal price = 10m, decimal taxRate = 0m, Guid? product = null, string description = "Widgets") =>
        new(product, description, qty, price, taxRate);

    private static PurchaseOrder ReceivedOrder() => OrderReceived([10], [10]);

    private static SupplierInvoice Record(PurchaseOrder? order = null, string number = "INV-100", DateOnly? due = null, decimal tax = 0m, decimal amount = 100m,
        params SupplierInvoiceLineInput[] lines) =>
        SupplierInvoice.Record(order ?? ReceivedOrder(), number, InvoiceDay, due, tax, amount, lines.Length == 0 ? [Line()] : lines, Clerk, Now);

    // ── recording ──────────────────────────────────────────────────────

    [Fact]
    public void A_recorded_invoice_is_pending_manual_and_belongs_to_the_suppliers_order()
    {
        var order = ReceivedOrder();

        var invoice = SupplierInvoice.Record(order, "INV-100", InvoiceDay, new DateOnly(2026, 12, 12), 14m, 114m, [Line(10, 10m, 14m)], Clerk, Now);

        invoice.Status.Should().Be(SupplierInvoiceStatus.Pending);
        invoice.SourceType.Should().Be(InvoiceSourceType.Manual);
        invoice.PurchaseOrderId.Should().Be(order.Id);
        invoice.SupplierId.Should().Be(order.SupplierId, "the supplier comes from the order, never from the caller");
        invoice.InvoiceNumber.Should().Be("INV-100");
        invoice.InvoiceDate.Should().Be(InvoiceDay);
        invoice.DueDate.Should().Be(new DateOnly(2026, 12, 12));
        invoice.TaxAmount.Amount.Should().Be(14m);
        invoice.Amount.Amount.Should().Be(114m);
        invoice.CurrencyCode.Should().Be("USD");
        invoice.CreatedByUserId.Should().Be(Clerk);
        invoice.CreatedAtUtc.Should().Be(Now);
        invoice.PaidAtUtc.Should().BeNull();
        invoice.Lines.Should().ContainSingle();
    }

    [Fact]
    public void Recording_an_invoice_announces_it_with_the_value_received_so_far()
    {
        var order = OrderReceived([10], [4]);                  // 4 units received at 10.00 = 40.00

        var invoice = SupplierInvoice.Record(order, "INV-7", InvoiceDay, null, 0m, 100m, [Line(10, 10m)], Clerk, Now);

        var recorded = invoice.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<SupplierInvoiceRecorded>().Which;
        recorded.SupplierInvoiceId.Should().Be(invoice.Id);
        recorded.InvoiceNumber.Should().Be("INV-7");
        recorded.PurchaseOrderId.Should().Be(order.Id);
        recorded.PoNumber.Should().Be("PO-000001");
        recorded.SupplierId.Should().Be(order.SupplierId);
        recorded.Amount.Should().Be(100m);
        recorded.ReceivedValue.Should().Be(40m);
        recorded.RecordedByUserId.Should().Be(Clerk);
    }

    [Fact]
    public void An_invoice_for_goods_not_received_yet_is_refused()
    {
        var order = Order(RequestLine(10, 10m));

        CodeOf(() => Record(order)).Should().Be("INVOICE_NO_RECEIPT");
    }

    [Fact]
    public void One_receipt_is_enough_even_when_the_order_is_only_partly_received()
    {
        var order = OrderReceived([10, 5], [1, 0]);

        var invoice = Record(order);

        invoice.Status.Should().Be(SupplierInvoiceStatus.Pending);
    }

    [Fact]
    public void An_invoice_may_be_for_more_than_the_value_received_because_no_threshold_is_invented()
    {
        // 🟧 Design 8.2 mentions an "amount reasonableness check" but defines none. Week 5 records the fact; Week 10's detector judges it.
        var order = OrderReceived([10], [1]);

        var invoice = SupplierInvoice.Record(order, "INV-9", InvoiceDay, null, 0m, 100m, [Line(10, 10m)], Clerk, Now);

        invoice.Amount.Amount.Should().Be(100m);
        invoice.DomainEvents.OfType<SupplierInvoiceRecorded>().Single().ReceivedValue.Should().Be(10m);
    }

    // ── the figures must add up ────────────────────────────────────────

    [Fact]
    public void The_lines_plus_the_tax_must_equal_the_total()
    {
        CodeOf(() => Record(amount: 99.99m)).Should().Be("INVOICE_TOTAL_MISMATCH");
        CodeOf(() => Record(amount: 100.01m)).Should().Be("INVOICE_TOTAL_MISMATCH");
        CodeOf(() => Record(tax: 14m, amount: 100m)).Should().Be("INVOICE_TOTAL_MISMATCH", "the tax counts: 100 + 14 is not 100");
    }

    [Fact]
    public void Several_lines_add_up()
    {
        var invoice = Record(tax: 2.5m, amount: 62.5m,
            lines: [Line(2, 10m, product: Guid.NewGuid()), Line(4, 10m, description: "Delivery"), Line(1, 0m, description: "Free sample")]);

        invoice.Lines.Should().HaveCount(3);
        invoice.Lines.Sum(l => l.LineTotal).Should().Be(60m);
    }

    [Fact]
    public void Fractions_of_a_cent_are_added_exactly()
    {
        var invoice = Record(amount: 10.7779m, lines: Line(7, 1.5397m, description: "Resin"));

        invoice.Lines[0].LineTotal.Should().Be(10.7779m, "7 x 1.5397, with no rounding");
        invoice.Amount.Amount.Should().Be(10.7779m);
        CodeOf(() => Record(amount: 10.78m, lines: Line(7, 1.5397m, description: "Resin"))).Should().Be("INVOICE_TOTAL_MISMATCH", "rounding the total to cents is a mismatch, not a tolerance");
    }

    [Fact]
    public void The_amount_and_the_tax_cannot_be_negative_or_too_precise()
    {
        CodeOf(() => Record(amount: -100m)).Should().Be("MONEY_NEGATIVE");
        CodeOf(() => Record(tax: -1m, amount: 99m)).Should().Be("MONEY_NEGATIVE");
        CodeOf(() => Record(amount: 100.12345m)).Should().Be("MONEY_PRECISION");
    }

    // ── header rules ───────────────────────────────────────────────────

    [Fact]
    public void The_invoice_number_is_trimmed_and_required()
    {
        Record(number: "  INV-5  ").InvoiceNumber.Should().Be("INV-5");

        CodeOf(() => Record(number: "   ")).Should().Be("INVOICE_NUMBER_INVALID");
        CodeOf(() => Record(number: new string('x', 51))).Should().Be("INVOICE_NUMBER_INVALID");
    }

    [Fact]
    public void The_due_date_cannot_be_before_the_invoice_date_but_can_be_the_same_day()
    {
        CodeOf(() => Record(due: InvoiceDay.AddDays(-1))).Should().Be("INVOICE_DUE_BEFORE_DATE");
        Record(due: InvoiceDay).DueDate.Should().Be(InvoiceDay);
    }

    [Fact]
    public void The_recorder_is_required()
    {
        CodeOf(() => SupplierInvoice.Record(ReceivedOrder(), "INV-1", InvoiceDay, null, 0m, 100m, [Line()], Guid.Empty, Now)).Should().Be("INVOICE_RECORDER_REQUIRED");
    }

    [Fact]
    public void An_invoice_needs_lines_and_has_a_ceiling()
    {
        var order = ReceivedOrder();

        CodeOf(() => SupplierInvoice.Record(order, "INV-1", InvoiceDay, null, 0m, 0m, [], Clerk, Now)).Should().Be("INVOICE_NO_LINES");
        CodeOf(() => SupplierInvoice.Record(order, "INV-1", InvoiceDay, null, 0m, 0m, Enumerable.Range(0, SupplierInvoice.MaxLines + 1).Select(_ => Line(1, 0m)).ToList(), Clerk, Now))
            .Should().Be("INVOICE_TOO_MANY_LINES");
    }

    // ── line rules ─────────────────────────────────────────────────────

    [Fact]
    public void A_line_needs_a_description_of_reasonable_length()
    {
        CodeOf(() => Record(lines: Line(description: " "))).Should().Be("INVOICE_LINE_DESCRIPTION_INVALID");
        CodeOf(() => Record(lines: Line(description: new string('x', 301)))).Should().Be("INVOICE_LINE_DESCRIPTION_INVALID");
    }

    [Fact]
    public void A_line_needs_a_positive_quantity()
    {
        CodeOf(() => Record(lines: Line(qty: 0))).Should().Be("INVOICE_LINE_QUANTITY_INVALID");
        CodeOf(() => Record(lines: Line(qty: -1))).Should().Be("INVOICE_LINE_QUANTITY_INVALID");
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    [InlineData(7.125)]
    public void A_tax_rate_is_a_percentage_with_at_most_two_decimals(double rate) =>
        CodeOf(() => Record(lines: Line(taxRate: (decimal)rate))).Should().Be("INVOICE_LINE_TAXRATE_INVALID");

    [Fact]
    public void A_line_price_cannot_be_negative()
    {
        CodeOf(() => Record(lines: Line(price: -1m))).Should().Be("MONEY_NEGATIVE");
    }

    [Fact]
    public void The_product_of_a_line_is_optional()
    {
        var invoice = Record(lines: Line(product: null));

        invoice.Lines[0].ProductId.Should().BeNull();
    }

    // ── paying and disputing ───────────────────────────────────────────

    [Fact]
    public void A_pending_invoice_can_be_paid_once()
    {
        var invoice = Record();

        invoice.MarkPaid(Now.AddDays(20));

        invoice.Status.Should().Be(SupplierInvoiceStatus.Paid);
        invoice.PaidAtUtc.Should().Be(Now.AddDays(20));
        CodeOf(() => invoice.MarkPaid(Now.AddDays(21))).Should().Be("INVOICE_NOT_PENDING");
        invoice.PaidAtUtc.Should().Be(Now.AddDays(20), "the second attempt changed nothing");
    }

    [Fact]
    public void A_pending_invoice_can_be_disputed_and_then_neither_paid_nor_disputed_again()
    {
        var invoice = Record();

        invoice.Dispute();

        invoice.Status.Should().Be(SupplierInvoiceStatus.Disputed);
        CodeOf(() => invoice.MarkPaid(Now)).Should().Be("INVOICE_NOT_PENDING");
        CodeOf(() => invoice.Dispute()).Should().Be("INVOICE_NOT_PENDING");
    }

    [Fact]
    public void A_paid_invoice_cannot_be_disputed()
    {
        var invoice = Record();
        invoice.MarkPaid(Now);

        CodeOf(() => invoice.Dispute()).Should().Be("INVOICE_NOT_PENDING");
        invoice.Status.Should().Be(SupplierInvoiceStatus.Paid);
    }
}