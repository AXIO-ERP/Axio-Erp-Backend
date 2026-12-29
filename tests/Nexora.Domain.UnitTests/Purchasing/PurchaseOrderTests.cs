using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

using static Nexora.Domain.UnitTests.Purchasing.OrderingSamples;

namespace Nexora.Domain.UnitTests.Purchasing;

public class PurchaseOrderTests
{
    private static PurchaseOrder Issue(PurchaseRequest? request = null, Supplier? supplier = null, DateOnly? expected = null, IReadOnlyCollection<PurchaseOrderLineTerms>? terms = null) =>
        PurchaseOrder.Issue("PO-000001", request ?? Request(), supplier ?? ActiveSupplier(), Clerk, Now, expected, terms);

    // ── issuing an order ───────────────────────────────────────────────

    [Fact]
    public void An_order_copies_the_lines_of_its_approved_request_and_starts_as_Issued()
    {
        var request = Request(PurchaseRequestStatus.Approved, RequestLine(10, 2.5m), RequestLine(4, 10m));
        var supplier = ActiveSupplier();

        var order = PurchaseOrder.Issue("PO-000007", request, supplier, Clerk, Now, null, null);

        order.Status.Should().Be(PurchaseOrderStatus.Issued);
        order.PoNumber.Should().Be("PO-000007");
        order.PurchaseRequestId.Should().Be(request.Id);
        order.SupplierId.Should().Be(supplier.Id);
        order.CreatedByUserId.Should().Be(Clerk);
        order.OrderDate.Should().Be(new DateOnly(2026, 11, 9));
        order.CurrencyCode.Should().Be("USD");
        order.Lines.Should().HaveCount(2);
        order.Lines.Select(l => l.ProductId).Should().Equal(request.Lines.Select(l => l.ProductId));
        order.Lines.Select(l => l.QuantityOrdered).Should().Equal(10, 4);
        order.Lines.Select(l => l.UnitPrice.Amount).Should().Equal(2.5m, 10m);
        order.Lines.Should().OnlyContain(l => l.QuantityReceived == 0 && !l.AllowOverReceipt);
        order.TotalAmount.Should().Be(10 * 2.5m + 4 * 10m);
        order.ReceivedValue.Should().Be(0m);
        order.HasReceivedGoods.Should().BeFalse();
        order.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void Issuing_an_order_announces_it_to_whoever_notifies_the_supplier()
    {
        var order = Issue(expected: new DateOnly(2026, 11, 30));

        var created = order.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseOrderCreated>().Which;
        created.PurchaseOrderId.Should().Be(order.Id);
        created.PoNumber.Should().Be("PO-000001");
        created.SupplierId.Should().Be(order.SupplierId);
        created.TotalAmount.Should().Be(order.TotalAmount);
        created.LineCount.Should().Be(1);
        created.CreatedByUserId.Should().Be(Clerk);
        created.ExpectedDeliveryDate.Should().Be(new DateOnly(2026, 11, 30));
    }

    [Fact]
    public void A_price_in_the_terms_replaces_the_estimate_for_that_product_only()
    {
        var first = RequestLine(10, 2.5m);
        var second = RequestLine(4, 10m);
        var request = Request(PurchaseRequestStatus.Approved, first, second);

        var order = Issue(request, terms: [new PurchaseOrderLineTerms(second.ProductId, 9.75m)]);

        order.Lines.Single(l => l.ProductId == first.ProductId).UnitPrice.Amount.Should().Be(2.5m, "no terms were given for it: the estimate stands");
        order.Lines.Single(l => l.ProductId == second.ProductId).UnitPrice.Amount.Should().Be(9.75m);
    }

    [Fact]
    public void Terms_can_allow_over_receipt_on_one_line()
    {
        var first = RequestLine();
        var second = RequestLine();
        var order = Issue(Request(PurchaseRequestStatus.Approved, first, second), terms: [new PurchaseOrderLineTerms(first.ProductId, null, AllowOverReceipt: true)]);

        order.Lines.Single(l => l.ProductId == first.ProductId).AllowOverReceipt.Should().BeTrue();
        order.Lines.Single(l => l.ProductId == second.ProductId).AllowOverReceipt.Should().BeFalse();
        order.Lines.Single(l => l.ProductId == first.ProductId).UnitPrice.Amount.Should().Be(2.5m, "terms without a price keep the estimate");
    }

    [Fact]
    public void Only_an_approved_request_can_become_an_order()
    {
        foreach (var status in new[] { PurchaseRequestStatus.Draft, PurchaseRequestStatus.PendingApproval, PurchaseRequestStatus.Rejected })
            CodeOf(() => Issue(Request(status))).Should().Be("PO_REQUEST_NOT_APPROVED", $"a {status} request has no approval behind it");
    }

    [Fact]
    public void The_supplier_must_be_active_and_not_deleted()
    {
        var inactive = ActiveSupplier();
        inactive.Deactivate();
        var deleted = ActiveSupplier();
        deleted.Delete();

        CodeOf(() => Issue(supplier: inactive)).Should().Be("SUPPLIER_INACTIVE");
        CodeOf(() => Issue(supplier: deleted)).Should().Be("SUPPLIER_INACTIVE");
    }

    [Fact]
    public void The_number_and_the_creator_are_required()
    {
        CodeOf(() => PurchaseOrder.Issue(" ", Request(), ActiveSupplier(), Clerk, Now, null, null)).Should().Be("PO_NUMBER_INVALID");
        CodeOf(() => PurchaseOrder.Issue(new string('x', 51), Request(), ActiveSupplier(), Clerk, Now, null, null)).Should().Be("PO_NUMBER_INVALID");
        CodeOf(() => PurchaseOrder.Issue("PO-1", Request(), ActiveSupplier(), Guid.Empty, Now, null, null)).Should().Be("PO_CREATOR_REQUIRED");
    }

    [Fact]
    public void The_expected_delivery_cannot_be_before_the_order_date_but_can_be_the_same_day()
    {
        CodeOf(() => Issue(expected: new DateOnly(2026, 11, 8))).Should().Be("PO_DELIVERY_BEFORE_ORDER");
        Issue(expected: new DateOnly(2026, 11, 9)).ExpectedDeliveryDate.Should().Be(new DateOnly(2026, 11, 9));
    }

    [Fact]
    public void Terms_for_a_product_that_is_not_on_the_request_are_refused()
    {
        CodeOf(() => Issue(terms: [new PurchaseOrderLineTerms(Guid.NewGuid(), 5m)])).Should().Be("PO_TERMS_UNKNOWN_PRODUCT");
    }

    [Fact]
    public void Terms_given_twice_for_one_product_are_refused()
    {
        var line = RequestLine();
        CodeOf(() => Issue(Request(PurchaseRequestStatus.Approved, line), terms: [new(line.ProductId, 5m), new(line.ProductId, 6m)])).Should().Be("PO_TERMS_DUPLICATE_PRODUCT");
    }

    [Fact]
    public void A_price_must_be_a_valid_amount_of_money()
    {
        var line = RequestLine();
        var request = Request(PurchaseRequestStatus.Approved, line);

        CodeOf(() => Issue(request, terms: [new(line.ProductId, -1m)])).Should().Be("MONEY_NEGATIVE");
        CodeOf(() => Issue(request, terms: [new(line.ProductId, 1.23456m)])).Should().Be("MONEY_PRECISION");
    }

    // ── cancelling ─────────────────────────────────────────────────────

    [Fact]
    public void An_order_that_received_nothing_can_be_cancelled()
    {
        var order = Order();

        order.Cancel(Manager, Now.AddHours(1));

        order.Status.Should().Be(PurchaseOrderStatus.Cancelled);
        order.IsOpen.Should().BeFalse();
        order.ModifiedAtUtc.Should().Be(Now.AddHours(1));
        order.ModifiedByUserId.Should().Be(Manager);
        order.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseOrderCancelled>().Which.CancelledByUserId.Should().Be(Manager);
    }

    [Fact]
    public void An_order_that_already_received_goods_cannot_be_cancelled()
    {
        var partial = OrderReceived([10, 5], [3, 0]);
        var full = OrderReceived([10], [10]);

        CodeOf(() => partial.Cancel(Manager, Now)).Should().Be("PO_NOT_CANCELLABLE");
        CodeOf(() => full.Cancel(Manager, Now)).Should().Be("PO_NOT_CANCELLABLE");
        partial.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived, "a refused cancellation changes nothing");
    }

    [Fact]
    public void Cancelling_twice_is_refused()
    {
        var order = Order();
        order.Cancel(Manager, Now);

        CodeOf(() => order.Cancel(Manager, Now)).Should().Be("PO_NOT_CANCELLABLE");
    }

    [Fact]
    public void A_cancelled_order_can_no_longer_receive_goods()
    {
        var order = Order();
        order.Cancel(Manager, Now);

        CodeOf(() => order.Receive("GR-000001", Warehouse, Clerk, Now, [new GoodsReceiptLineInput(order.Lines[0].Id, 1)])).Should().Be("PO_NOT_RECEIVABLE");
    }
}