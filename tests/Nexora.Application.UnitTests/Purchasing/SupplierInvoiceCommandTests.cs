using FluentAssertions;

using FluentValidation;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Purchasing.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.UnitTests.Purchasing;

public class RecordSupplierInvoiceTests
{
    private readonly PurchasingWorld _w = new();

    private RecordSupplierInvoiceCommandHandler Handler(Guid? user = null) =>
        new(_w.Orders, _w.Invoices, _w.Products, _w.Db, _w.Audit, _w.As(user ?? _w.Clerk), _w.Clock);

    /// <summary>An invoice for the 5 units of the order at 2.00 plus 1.00 tax: 11.00 in all.</summary>
    private static RecordSupplierInvoiceCommand Invoice(PurchaseOrder order, string number = "INV-1", decimal tax = 1m, decimal amount = 11m, params SupplierInvoiceLineInput[] lines) =>
        new(order.Id, number, new DateOnly(2026, 11, 6), new DateOnly(2026, 12, 6), tax, amount,
            lines.Length > 0 ? lines : [new SupplierInvoiceLineInput(order.Lines[0].ProductId, "Parts", 5, 2m, 10m)]);

    [Fact]
    public async Task An_invoice_is_recorded_against_an_order_that_received_goods()
    {
        var order = _w.ExistingOrderReceived(2);

        var dto = await Handler().Handle(Invoice(order), default);

        dto.InvoiceNumber.Should().Be("INV-1");
        dto.Status.Should().Be("Pending");
        dto.PurchaseOrderId.Should().Be(order.Id);
        dto.PoNumber.Should().Be(order.PoNumber);
        dto.SupplierId.Should().Be(order.SupplierId);
        dto.Amount.Should().Be(11m);
        dto.TaxAmount.Should().Be(1m);
        _w.Db.Invoices.Should().ContainSingle();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task The_supplier_is_always_the_suppliers_of_the_order()
    {
        var order = _w.ExistingOrderReceived(2);

        await Handler().Handle(Invoice(order), default);

        _w.Db.Invoices.Single().SupplierId.Should().Be(order.SupplierId);
    }

    [Fact]
    public async Task The_event_carries_the_value_of_what_was_actually_received_for_the_anomaly_detector_of_week_10()
    {
        var order = _w.ExistingOrderReceived(2);        // 2 × 2.00

        await Handler().Handle(Invoice(order), default);

        var recorded = _w.Db.Invoices.Single().DomainEvents.Should().ContainSingle().Which.Should().BeOfType<SupplierInvoiceRecorded>().Which;
        recorded.Amount.Should().Be(11m);
        recorded.ReceivedValue.Should().Be(4m);
        recorded.PoNumber.Should().Be(order.PoNumber);
    }

    [Fact]
    public async Task An_order_that_received_nothing_cannot_be_invoiced()
    {
        var order = _w.ExistingOrder();

        var act = () => Handler().Handle(Invoice(order), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("INVOICE_NO_RECEIPT");
        _w.Db.Invoices.Should().BeEmpty();
    }

    [Fact]
    public async Task The_invoice_number_is_trimmed()
    {
        var order = _w.ExistingOrderReceived(2);

        var dto = await Handler().Handle(Invoice(order, "  INV-77  "), default);

        dto.InvoiceNumber.Should().Be("INV-77");
    }

    [Fact]
    public async Task The_same_supplier_cannot_bill_the_same_number_twice_even_in_another_case()
    {
        var order = _w.ExistingOrderReceived(2);
        await Handler().Handle(Invoice(order, "INV-1"), default);

        var act = () => Handler().Handle(Invoice(order, "inv-1"), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("INVOICE_DUPLICATE");
        _w.Db.Invoices.Should().ContainSingle();
    }

    [Fact]
    public async Task The_duplicate_check_looks_at_the_trimmed_number()
    {
        // The domain trims the number it stores, so the handler must trim the number it CHECKS: "  INV-1  " is the invoice "INV-1".
        var order = _w.ExistingOrderReceived(2);
        await Handler().Handle(Invoice(order, "INV-1"), default);

        var act = () => Handler().Handle(Invoice(order, "  INV-1  "), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("INVOICE_DUPLICATE");
        _w.Db.Invoices.Should().ContainSingle();
    }

    [Fact]
    public async Task Another_supplier_may_use_the_same_number()
    {
        var first = _w.ExistingOrderReceived(2);
        await Handler().Handle(Invoice(first, "INV-1"), default);
        var second = _w.ExistingOrder(_w.ExistingSupplier("Delta"));
        second.Receive("GR-900010", _w.ExistingWarehouse("W9").Id, _w.Clerk, _w.Clock.Now, [new GoodsReceiptLineInput(second.Lines[0].Id, 1)]);

        await Handler().Handle(Invoice(second, "INV-1"), default);

        _w.Db.Invoices.Should().HaveCount(2);
    }

    [Fact]
    public async Task Lines_and_tax_that_do_not_add_up_to_the_total_are_a_422_and_nothing_is_saved()
    {
        var order = _w.ExistingOrderReceived(2);

        var act = () => Handler().Handle(Invoice(order, amount: 12m), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("INVOICE_TOTAL_MISMATCH");
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_order_is_a_400_naming_the_field()
    {
        var order = _w.ExistingOrderReceived(2);

        var act = () => Handler().Handle(Invoice(order) with { PurchaseOrderId = Guid.NewGuid() }, default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("PurchaseOrderId");
    }

    [Fact]
    public async Task A_product_on_a_line_that_does_not_exist_is_a_400_naming_the_line()
    {
        var order = _w.ExistingOrderReceived(2);
        var line = new SupplierInvoiceLineInput(Guid.NewGuid(), "Ghost", 5, 2m, 10m);

        var act = () => Handler().Handle(Invoice(order, lines: line), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("Lines[0].ProductId");
    }

    [Fact]
    public async Task A_line_without_a_product_is_fine_freight_and_fees_have_no_product()
    {
        var order = _w.ExistingOrderReceived(2);
        var lines = new[]
        {
            new SupplierInvoiceLineInput(order.Lines[0].ProductId, "Parts", 5, 2m, 10m),
            new SupplierInvoiceLineInput(null, "Freight", 1, 4m, 0m),
        };

        var dto = await Handler().Handle(Invoice(order, tax: 1m, amount: 15m, lines: lines), default);

        dto.Lines.Should().HaveCount(2);
        dto.Lines[1].ProductId.Should().BeNull();
    }

    [Fact]
    public async Task A_discontinued_product_may_still_be_billed_because_an_invoice_is_a_fact_not_a_request()
    {
        var order = _w.ExistingOrderReceived(2);
        _w.Products.Products[order.Lines[0].ProductId] = _w.Products.Products[order.Lines[0].ProductId] with { IsActive = false };

        var dto = await Handler().Handle(Invoice(order), default);

        dto.Status.Should().Be("Pending");
    }

    [Fact]
    public async Task The_lines_get_an_explicit_audit_row()
    {
        var order = _w.ExistingOrderReceived(2);

        await Handler().Handle(Invoice(order), default);

        _w.Audit.Explicit.Should().ContainSingle().Which.EntityType.Should().Be("SupplierInvoiceLines");
    }
}

public class SupplierInvoiceLifecycleTests
{
    private readonly PurchasingWorld _w = new();

    [Fact]
    public async Task A_pending_invoice_can_be_marked_paid_with_the_time_of_payment()
    {
        var invoice = _w.ExistingInvoice();

        var dto = await new MarkSupplierInvoicePaidCommandHandler(_w.Invoices, _w.Db, _w.Clock).Handle(new MarkSupplierInvoicePaidCommand(invoice.Id), default);

        dto.Status.Should().Be("Paid");
        dto.PaidAtUtc.Should().Be(_w.Clock.Now);
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task A_pending_invoice_can_be_disputed()
    {
        var invoice = _w.ExistingInvoice();

        var dto = await new DisputeSupplierInvoiceCommandHandler(_w.Invoices, _w.Db).Handle(new DisputeSupplierInvoiceCommand(invoice.Id), default);

        dto.Status.Should().Be("Disputed");
        dto.PaidAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task There_is_no_way_back_from_paid_or_disputed()
    {
        var paid = _w.ExistingInvoice("INV-P");
        var disputed = _w.ExistingInvoice("INV-D");
        await new MarkSupplierInvoicePaidCommandHandler(_w.Invoices, _w.Db, _w.Clock).Handle(new MarkSupplierInvoicePaidCommand(paid.Id), default);
        await new DisputeSupplierInvoiceCommandHandler(_w.Invoices, _w.Db).Handle(new DisputeSupplierInvoiceCommand(disputed.Id), default);

        var payAgain = () => new MarkSupplierInvoicePaidCommandHandler(_w.Invoices, _w.Db, _w.Clock).Handle(new MarkSupplierInvoicePaidCommand(paid.Id), default);
        var disputePaid = () => new DisputeSupplierInvoiceCommandHandler(_w.Invoices, _w.Db).Handle(new DisputeSupplierInvoiceCommand(paid.Id), default);
        var payDisputed = () => new MarkSupplierInvoicePaidCommandHandler(_w.Invoices, _w.Db, _w.Clock).Handle(new MarkSupplierInvoicePaidCommand(disputed.Id), default);

        (await payAgain.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("INVOICE_NOT_PENDING");
        (await disputePaid.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("INVOICE_NOT_PENDING");
        (await payDisputed.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("INVOICE_NOT_PENDING");
    }

    [Fact]
    public async Task An_unknown_invoice_is_a_404()
    {
        var pay = () => new MarkSupplierInvoicePaidCommandHandler(_w.Invoices, _w.Db, _w.Clock).Handle(new MarkSupplierInvoicePaidCommand(Guid.NewGuid()), default);
        var dispute = () => new DisputeSupplierInvoiceCommandHandler(_w.Invoices, _w.Db).Handle(new DisputeSupplierInvoiceCommand(Guid.NewGuid()), default);

        await pay.Should().ThrowAsync<NotFoundException>();
        await dispute.Should().ThrowAsync<NotFoundException>();
    }
}

public class RecordSupplierInvoiceValidatorTests
{
    private static RecordSupplierInvoiceCommand Valid() =>
        new(Guid.NewGuid(), "INV-1", new DateOnly(2026, 11, 6), null, 1m, 11m, [new SupplierInvoiceLineInput(null, "Parts", 5, 2m, 10m)]);

    private static IReadOnlyList<string> Fields(FluentValidation.Results.ValidationResult r) => r.Errors.Select(e => e.PropertyName).Distinct().ToList();
    private static FluentValidation.Results.ValidationResult Check(RecordSupplierInvoiceCommand c) => new RecordSupplierInvoiceCommandValidator().Validate(c);

    [Fact]
    public void A_complete_command_is_valid() => Check(Valid()).IsValid.Should().BeTrue();

    [Fact]
    public void The_number_is_required_and_limited_to_the_schema_width()
    {
        Fields(Check(Valid() with { InvoiceNumber = "" })).Should().Equal("InvoiceNumber");
        Check(Valid() with { InvoiceNumber = new string('x', 50) }).IsValid.Should().BeTrue();
        Check(Valid() with { InvoiceNumber = new string('x', 51) }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Money_is_not_negative_and_has_at_most_four_decimals()
    {
        Fields(Check(Valid() with { TaxAmount = -1m })).Should().Equal("TaxAmount");
        Fields(Check(Valid() with { Amount = -1m })).Should().Equal("Amount");
        Fields(Check(Valid() with { Amount = 1.00001m })).Should().Equal("Amount");
        Check(Valid() with { Amount = 11.0001m }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void At_least_one_line_and_each_line_is_checked()
    {
        Fields(Check(Valid() with { Lines = [] })).Should().Equal("Lines");

        Fields(Check(Valid() with { Lines = [new SupplierInvoiceLineInput(null, "", 0, -1m, 101m)] }))
            .Should().BeEquivalentTo(new[] { "Lines[0].Description", "Lines[0].Quantity", "Lines[0].UnitPrice", "Lines[0].TaxRate" });
    }

    [Fact]
    public void A_tax_rate_is_a_percentage_with_at_most_two_decimals()
    {
        Check(Valid() with { Lines = [new SupplierInvoiceLineInput(null, "x", 1, 1m, 14.25m)] }).IsValid.Should().BeTrue();
        Check(Valid() with { Lines = [new SupplierInvoiceLineInput(null, "x", 1, 1m, 14.255m)] }).IsValid.Should().BeFalse();
    }

    [Fact]
    public void The_invoice_date_is_required()
    {
        Fields(Check(Valid() with { InvoiceDate = default })).Should().Equal("InvoiceDate");
    }
}