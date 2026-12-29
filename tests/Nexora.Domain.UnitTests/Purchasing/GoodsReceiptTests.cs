using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

using static Nexora.Domain.UnitTests.Purchasing.OrderingSamples;

namespace Nexora.Domain.UnitTests.Purchasing;

/// <summary>Receiving goods against an order (design 7.3, 8.2): the quantities, the roll-up of the order status, and the receipt document.</summary>
public class GoodsReceiptTests
{
    private static GoodsReceipt Receive(PurchaseOrder order, params GoodsReceiptLineInput[] lines) =>
        order.Receive("GR-000001", Warehouse, Clerk, Now.AddDays(3), lines);

    private static GoodsReceiptLineInput Of(PurchaseOrder order, int lineIndex, int qty, Guid? batch = null, IReadOnlyList<Guid>? serials = null) =>
        new(order.Lines[lineIndex].Id, qty, batch, serials);

    // ── a delivery and the roll-up ─────────────────────────────────────

    [Fact]
    public void Receiving_everything_that_was_ordered_makes_the_order_FullyReceived()
    {
        var order = Order(RequestLine(10), RequestLine(4));

        var receipt = Receive(order, Of(order, 0, 10), Of(order, 1, 4));

        order.Status.Should().Be(PurchaseOrderStatus.FullyReceived);
        order.IsOpen.Should().BeFalse();
        order.Lines.Select(l => l.QuantityReceived).Should().Equal(10, 4);
        receipt.TotalQuantity.Should().Be(14);
    }

    [Fact]
    public void Receiving_part_of_it_makes_the_order_PartiallyReceived_and_leaves_it_open()
    {
        var order = Order(RequestLine(10), RequestLine(4));

        Receive(order, Of(order, 0, 6));

        order.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived);
        order.IsOpen.Should().BeTrue();
        order.Lines[0].QuantityOutstanding.Should().Be(4);
        order.Lines[1].QuantityOutstanding.Should().Be(4, "this line has not been touched");
    }

    [Fact]
    public void An_order_moves_Issued_then_PartiallyReceived_then_FullyReceived_over_several_deliveries()
    {
        var order = Order(RequestLine(10), RequestLine(4));
        order.Status.Should().Be(PurchaseOrderStatus.Issued);

        Receive(order, Of(order, 0, 10));
        order.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived, "one line is complete but the other has not arrived");

        order.Receive("GR-000002", Warehouse, Clerk, Now, [Of(order, 1, 1)]);
        order.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived);

        order.Receive("GR-000003", Warehouse, Clerk, Now, [Of(order, 1, 3)]);
        order.Status.Should().Be(PurchaseOrderStatus.FullyReceived);
    }

    [Fact]
    public void The_receipt_records_who_what_where_and_when()
    {
        var order = Order();
        var batch = Guid.NewGuid();

        var receipt = Receive(order, Of(order, 0, 5, batch));

        receipt.ReceiptNumber.Should().Be("GR-000001");
        receipt.PurchaseOrderId.Should().Be(order.Id);
        receipt.WarehouseId.Should().Be(Warehouse);
        receipt.ReceivedByUserId.Should().Be(Clerk);
        receipt.ReceivedAtUtc.Should().Be(Now.AddDays(3));
        receipt.Lines.Should().ContainSingle();
        receipt.Lines[0].PurchaseOrderLineId.Should().Be(order.Lines[0].Id);
        receipt.Lines[0].QuantityReceived.Should().Be(5);
        receipt.Lines[0].BatchId.Should().Be(batch);
        receipt.Lines[0].SerialNumberIds.Should().BeEmpty();
    }

    [Fact]
    public void Every_receipt_touches_the_order_row_so_the_row_version_guards_it()
    {
        var order = Order(RequestLine(10));

        Receive(order, Of(order, 0, 3));
        order.ModifiedAtUtc.Should().Be(Now.AddDays(3));
        order.ModifiedByUserId.Should().Be(Clerk);

        var later = Now.AddDays(5);
        order.Receive("GR-000002", Warehouse, Manager, later, [Of(order, 0, 2)]);
        order.ModifiedAtUtc.Should().Be(later, "the status stayed PartiallyReceived, but the row still changed");
        order.ModifiedByUserId.Should().Be(Manager);
    }

    [Fact]
    public void The_value_received_so_far_follows_the_order_prices()
    {
        var order = Order(RequestLine(10, 2m), RequestLine(4, 10m));

        Receive(order, Of(order, 0, 5), Of(order, 1, 1));

        order.ReceivedValue.Should().Be(5 * 2m + 1 * 10m);
        order.HasReceivedGoods.Should().BeTrue();
    }

    // ── the event ──────────────────────────────────────────────────────

    [Fact]
    public void Receiving_announces_what_arrived_added_up_per_product()
    {
        var order = Order(RequestLine(10), RequestLine(4));
        var productOfFirst = order.Lines[0].ProductId;

        // two receipt lines for the same order line (two batches): the announcement says 10 of that product, not two lines
        var receipt = Receive(order, Of(order, 0, 6, Guid.NewGuid()), Of(order, 0, 4, Guid.NewGuid()));

        var received = order.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<GoodsReceived>().Which;
        received.GoodsReceiptId.Should().Be(receipt.Id);
        received.ReceiptNumber.Should().Be("GR-000001");
        received.PurchaseOrderId.Should().Be(order.Id);
        received.PoNumber.Should().Be("PO-000001");
        received.WarehouseId.Should().Be(Warehouse);
        received.ReceivedByUserId.Should().Be(Clerk);
        received.PurchaseOrderFullyReceived.Should().BeFalse("the second line has not arrived");
        received.Lines.Should().ContainSingle().Which.Should().Be(new GoodsReceivedLine(productOfFirst, 10));
    }

    [Fact]
    public void The_announcement_says_when_the_order_is_complete()
    {
        var order = Order(RequestLine(3));

        Receive(order, Of(order, 0, 3));

        order.DomainEvents.OfType<GoodsReceived>().Single().PurchaseOrderFullyReceived.Should().BeTrue("design 8.3: notify the Purchasing Manager if fully received");
    }

    // ── quantities ─────────────────────────────────────────────────────

    [Fact]
    public void More_than_is_outstanding_is_refused_and_nothing_changes()
    {
        var order = Order(RequestLine(10));
        Receive(order, Of(order, 0, 8));
        order.ClearDomainEvents();

        var ex = FluentActions.Invoking(() => order.Receive("GR-000002", Warehouse, Clerk, Now, [Of(order, 0, 3)])).Should().Throw<DomainException>().Which;

        ex.Code.Should().Be("GR_EXCEEDS_ORDERED");
        ex.Message.Should().Contain("2 more");
        order.Lines[0].QuantityReceived.Should().Be(8);
        order.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived);
        order.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Two_receipt_lines_for_one_order_line_are_checked_together()
    {
        var order = Order(RequestLine(10));

        CodeOf(() => Receive(order, Of(order, 0, 7, Guid.NewGuid()), Of(order, 0, 4, Guid.NewGuid()))).Should().Be("GR_EXCEEDS_ORDERED", "7 + 4 is 11, more than the 10 ordered");
        order.Lines[0].QuantityReceived.Should().Be(0);

        Receive(order, Of(order, 0, 6, Guid.NewGuid()), Of(order, 0, 4, Guid.NewGuid()));
        order.Status.Should().Be(PurchaseOrderStatus.FullyReceived);
    }

    [Fact]
    public void A_line_that_allows_over_receipt_may_receive_more_than_ordered()
    {
        var line = RequestLine(10);
        var order = PurchaseOrder.Issue("PO-000001", Request(PurchaseRequestStatus.Approved, line), ActiveSupplier(), Clerk, Now, null,
            [new PurchaseOrderLineTerms(line.ProductId, null, AllowOverReceipt: true)]);

        Receive(order, Of(order, 0, 12));

        order.Lines[0].QuantityReceived.Should().Be(12);
        order.Lines[0].QuantityOutstanding.Should().Be(0);
        order.Status.Should().Be(PurchaseOrderStatus.FullyReceived);
    }

    [Fact]
    public void Over_receipt_is_still_a_number_that_must_fit()
    {
        var line = RequestLine(5);
        var untouched = RequestLine(5);                      // keeps the order open, so the second receipt reaches the overflow guard
        var order = PurchaseOrder.Issue("PO-000001", Request(PurchaseRequestStatus.Approved, line, untouched), ActiveSupplier(), Clerk, Now, null,
            [new PurchaseOrderLineTerms(line.ProductId, null, AllowOverReceipt: true)]);
        Receive(order, Of(order, 0, int.MaxValue));

        CodeOf(() => order.Receive("GR-000002", Warehouse, Clerk, Now, [Of(order, 0, 1)])).Should().Be("GR_QUANTITY_TOO_LARGE");
        order.Lines[0].QuantityReceived.Should().Be(int.MaxValue);
    }

    [Fact]
    public void A_line_that_is_not_on_the_order_is_refused()
    {
        var order = Order();

        CodeOf(() => Receive(order, new GoodsReceiptLineInput(Guid.NewGuid(), 1))).Should().Be("GR_LINE_NOT_ON_ORDER");
    }

    [Fact]
    public void A_bad_second_line_leaves_the_first_line_untouched()
    {
        var order = Order(RequestLine(10), RequestLine(4));

        CodeOf(() => Receive(order, Of(order, 0, 5), Of(order, 1, 99))).Should().Be("GR_EXCEEDS_ORDERED");

        order.Lines.Select(l => l.QuantityReceived).Should().Equal(0, 0);
        order.Status.Should().Be(PurchaseOrderStatus.Issued);
        order.DomainEvents.Should().BeEmpty();
        order.ModifiedAtUtc.Should().BeNull();
    }

    [Fact]
    public void A_mix_of_complete_and_incomplete_lines_is_partially_received()
    {
        var line = RequestLine(5);
        var other = RequestLine(5);
        var order = PurchaseOrder.Issue("PO-000001", Request(PurchaseRequestStatus.Approved, line, other), ActiveSupplier(), Clerk, Now, null,
            [new PurchaseOrderLineTerms(line.ProductId, null, AllowOverReceipt: true)]);

        Receive(order, Of(order, 0, 9));          // first line over-received, second untouched

        order.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived, "one complete line does not complete the order");
    }

    // ── the state of the order ─────────────────────────────────────────

    [Fact]
    public void A_fully_received_order_cannot_receive_more()
    {
        var order = OrderReceived([5], [5]);

        CodeOf(() => Receive(order, Of(order, 0, 1))).Should().Be("PO_NOT_RECEIVABLE");
    }

    // ── the receipt itself ─────────────────────────────────────────────

    [Fact]
    public void A_receipt_needs_at_least_one_line()
    {
        CodeOf(() => Receive(Order())).Should().Be("GR_NO_LINES");
    }

    [Fact]
    public void A_receipt_line_must_receive_at_least_one_unit()
    {
        var order = Order();

        CodeOf(() => Receive(order, Of(order, 0, 0))).Should().Be("GR_LINE_QUANTITY_INVALID");
        CodeOf(() => Receive(order, Of(order, 0, -2))).Should().Be("GR_LINE_QUANTITY_INVALID");
    }

    [Fact]
    public void The_number_the_warehouse_and_the_receiver_are_required()
    {
        var order = Order();
        var lines = new[] { Of(order, 0, 1) };

        CodeOf(() => order.Receive(" ", Warehouse, Clerk, Now, lines)).Should().Be("GR_NUMBER_INVALID");
        CodeOf(() => order.Receive(new string('x', 51), Warehouse, Clerk, Now, lines)).Should().Be("GR_NUMBER_INVALID");
        CodeOf(() => order.Receive("GR-1", Guid.Empty, Clerk, Now, lines)).Should().Be("GR_WAREHOUSE_REQUIRED");
        CodeOf(() => order.Receive("GR-1", Warehouse, Guid.Empty, Now, lines)).Should().Be("GR_RECEIVER_REQUIRED");
    }

    [Fact]
    public void A_receipt_has_at_most_as_many_lines_as_an_order_can_have()
    {
        var order = Order();
        var tooMany = Enumerable.Range(0, PurchaseOrder.MaxLines + 1).Select(_ => Of(order, 0, 1)).ToList();

        CodeOf(() => order.Receive("GR-1", Warehouse, Clerk, Now, tooMany)).Should().Be("GR_TOO_MANY_LINES");
    }

    // ── serial numbers ─────────────────────────────────────────────────

    [Fact]
    public void A_serial_line_lists_one_serial_number_per_unit()
    {
        var order = Order(RequestLine(3));
        var serials = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        var receipt = Receive(order, Of(order, 0, 3, serials: serials));

        receipt.Lines[0].SerialNumberIds.Should().Equal(serials);
    }

    [Fact]
    public void The_number_of_serials_must_match_the_quantity()
    {
        var order = Order(RequestLine(3));

        CodeOf(() => Receive(order, Of(order, 0, 3, serials: [Guid.NewGuid(), Guid.NewGuid()]))).Should().Be("GR_SERIALS_MISMATCH");
    }

    [Fact]
    public void A_serial_number_cannot_be_listed_twice()
    {
        var order = Order(RequestLine(2));
        var serial = Guid.NewGuid();

        CodeOf(() => Receive(order, Of(order, 0, 2, serials: [serial, serial]))).Should().Be("GR_SERIAL_DUPLICATE");
    }

    [Fact]
    public void The_same_serial_number_on_two_lines_of_one_receipt_is_refused()
    {
        var order = Order(RequestLine(1), RequestLine(1));
        var serial = Guid.NewGuid();

        CodeOf(() => Receive(order, Of(order, 0, 1, serials: [serial]), Of(order, 1, 1, serials: [serial]))).Should().Be("GR_SERIAL_DUPLICATE");
        order.Status.Should().Be(PurchaseOrderStatus.Issued);
    }

    [Fact]
    public void An_empty_serial_id_is_refused()
    {
        var order = Order(RequestLine(1));

        CodeOf(() => Receive(order, Of(order, 0, 1, serials: [Guid.Empty]))).Should().Be("GR_SERIAL_INVALID");
    }
}