using FluentAssertions;

using FluentValidation;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.UnitTests.Purchasing;

public class RecordGoodsReceiptTests
{
    private readonly PurchasingWorld _w = new();
    private readonly WarehouseReference _warehouse;

    public RecordGoodsReceiptTests() => _warehouse = _w.ExistingWarehouse("MAIN");

    private RecordGoodsReceiptCommandHandler Handler(Guid? user = null) =>
        new(_w.Orders, _w.Receipts, _w.DocumentNumbers, _w.Warehouses, _w.Stock, _w.Transaction, _w.Audit, _w.As(user ?? _w.Receiver), _w.Clock);

    private RecordGoodsReceiptCommand Receive(PurchaseOrder order, params GoodsReceiptLineInput[] lines) =>
        new(order.Id, _warehouse.Id, lines);

    private static GoodsReceiptLineInput Line(PurchaseOrder order, int qty, Guid? batch = null, IReadOnlyList<Guid>? serials = null, int index = 0) =>
        new(order.Lines[index].Id, qty, batch, serials);

    // ───────────────────────────────────────── the happy paths ─────────────────────────────────────────
    [Fact]
    public async Task Receiving_everything_completes_the_order_and_books_the_stock()
    {
        var order = _w.ExistingOrder();

        var dto = await Handler().Handle(Receive(order, Line(order, 5)), default);

        dto.ReceiptNumber.Should().Be("GR-000001");
        dto.PoNumber.Should().Be(order.PoNumber);
        dto.PurchaseOrderStatus.Should().Be("FullyReceived");
        dto.WarehouseId.Should().Be(_warehouse.Id);
        dto.ReceivedByUserId.Should().Be(_w.Receiver);
        dto.ReceivedAtUtc.Should().Be(_w.Clock.Now);
        dto.TotalQuantity.Should().Be(5);
        dto.Lines.Single().ProductId.Should().Be(order.Lines[0].ProductId);

        _w.Db.Receipts.Should().ContainSingle();
        order.Lines[0].QuantityReceived.Should().Be(5);
        var movement = _w.Stock.Committed.Should().ContainSingle().Which;
        movement.ProductId.Should().Be(order.Lines[0].ProductId);
        movement.WarehouseId.Should().Be(_warehouse.Id);
        movement.Quantity.Should().Be(5);
        movement.ReferenceType.Should().Be("GoodsReceipt");
        movement.ReferenceId.Should().Be(dto.Id);
    }

    [Fact]
    public async Task Receiving_part_of_the_order_leaves_it_partially_received()
    {
        var order = _w.ExistingOrder();

        var dto = await Handler().Handle(Receive(order, Line(order, 2)), default);

        dto.PurchaseOrderStatus.Should().Be("PartiallyReceived");
        order.Lines[0].QuantityOutstanding.Should().Be(3);
    }

    [Fact]
    public async Task The_rest_of_the_order_can_arrive_in_a_second_receipt()
    {
        var order = _w.ExistingOrder();
        await Handler().Handle(Receive(order, Line(order, 2)), default);

        var second = await Handler().Handle(Receive(order, Line(order, 3)), default);

        second.ReceiptNumber.Should().Be("GR-000002");
        second.PurchaseOrderStatus.Should().Be("FullyReceived");
        _w.Stock.Committed.Sum(m => m.Quantity).Should().Be(5);
    }

    [Fact]
    public async Task The_whole_receipt_is_one_commit_across_both_modules()
    {
        var order = _w.ExistingOrder();

        await Handler().Handle(Receive(order, Line(order, 5)), default);

        _w.Transaction.Runs.Should().Be(1);
        _w.Transaction.Commits.Should().Be(1);
        _w.Db.SaveCount.Should().Be(1);
        _w.Stock.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task A_complete_receipt_tells_the_outside_world_so_in_one_event()
    {
        var order = _w.ExistingOrder();

        await Handler().Handle(Receive(order, Line(order, 5)), default);

        var received = order.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<GoodsReceived>().Which;
        received.PurchaseOrderFullyReceived.Should().BeTrue();
        received.WarehouseId.Should().Be(_warehouse.Id);
        received.Lines.Should().ContainSingle().Which.Quantity.Should().Be(5);
    }

    [Fact]
    public async Task The_receipt_lines_get_an_explicit_audit_row_and_so_does_each_stock_change()
    {
        var order = _w.ExistingOrder();

        await Handler().Handle(Receive(order, Line(order, 5)), default);

        _w.Audit.Explicit.Select(r => (r.EntityType, r.Action)).Should().BeEquivalentTo(new[]
        {
            ("GoodsReceiptLines", "GoodsReceipt.Recorded"),
            ("StockItem", "StockItem.Updated"),
        });
        _w.Audit.Explicit.Should().OnlyContain(r => r.ActorId == _w.Receiver);
    }

    [Fact]
    public async Task Two_batches_of_one_product_are_ONE_stock_audit_row_with_the_summed_delta()
    {
        var order = _w.ExistingOrder();

        await Handler().Handle(Receive(order, Line(order, 2, Guid.NewGuid()), Line(order, 3, Guid.NewGuid())), default);

        _w.Audit.Explicit.Count(r => r.EntityType == "StockItem").Should().Be(1);
    }

    // ───────────────────────────────────────── quantities ─────────────────────────────────────────
    [Fact]
    public async Task Receiving_more_than_was_ordered_is_a_422_and_books_nothing()
    {
        var order = _w.ExistingOrder();

        var act = () => Handler().Handle(Receive(order, Line(order, 6)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("GR_EXCEEDS_ORDERED");
        _w.Db.Receipts.Should().BeEmpty();
        _w.Stock.Committed.Should().BeEmpty();
        _w.Stock.Pending.Should().BeEmpty();
        _w.Db.SaveCount.Should().Be(0);
        _w.Transaction.Rollbacks.Should().Be(1);
    }

    [Fact]
    public async Task An_over_receipt_is_accepted_when_the_terms_of_that_line_allow_it()
    {
        var order = _w.ExistingOrder(allowOverReceipt: true);

        var dto = await Handler().Handle(Receive(order, Line(order, 8)), default);

        dto.PurchaseOrderStatus.Should().Be("FullyReceived");
        _w.Stock.Committed.Single().Quantity.Should().Be(8);
    }

    [Fact]
    public async Task Two_receipt_lines_for_the_same_order_line_are_summed_against_what_is_left()
    {
        var order = _w.ExistingOrder();
        var batchA = Guid.NewGuid();
        var batchB = Guid.NewGuid();

        var act = () => Handler().Handle(Receive(order, Line(order, 3, batchA), Line(order, 3, batchB)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("GR_EXCEEDS_ORDERED");
    }

    [Fact]
    public async Task Two_batches_of_one_product_are_two_movements_with_their_own_batch()
    {
        var order = _w.ExistingOrder();
        var batchA = Guid.NewGuid();
        var batchB = Guid.NewGuid();

        await Handler().Handle(Receive(order, Line(order, 2, batchA), Line(order, 3, batchB)), default);

        _w.Stock.Committed.Select(m => (m.BatchId, m.Quantity)).Should().BeEquivalentTo(new[] { ((Guid?)batchA, 2), ((Guid?)batchB, 3) });
    }

    [Fact]
    public async Task A_serial_tracked_line_is_one_movement_per_serial_number()
    {
        var order = _w.ExistingOrder();
        var batch = Guid.NewGuid();
        var serials = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        var dto = await Handler().Handle(Receive(order, Line(order, 3, batch, serials)), default);

        dto.Lines.Single().SerialNumberIds.Should().BeEquivalentTo(serials);
        _w.Stock.Committed.Should().HaveCount(3);
        _w.Stock.Committed.Should().OnlyContain(m => m.Quantity == 1 && m.BatchId == batch);
        _w.Stock.Committed.Select(m => m.SerialNumberId).Should().BeEquivalentTo(serials.Select(s => (Guid?)s));
    }

    [Fact]
    public async Task Serial_numbers_that_do_not_match_the_quantity_are_a_422()
    {
        var order = _w.ExistingOrder();

        var act = () => Handler().Handle(Receive(order, Line(order, 3, null, [Guid.NewGuid()])), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("GR_SERIALS_MISMATCH");
    }

    // ───────────────────────────────────────── the order and the warehouse ─────────────────────────────────────────
    [Fact]
    public async Task A_line_that_is_not_on_the_order_is_a_422()
    {
        var order = _w.ExistingOrder();

        var act = () => Handler().Handle(Receive(order, new GoodsReceiptLineInput(Guid.NewGuid(), 1)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("GR_LINE_NOT_ON_ORDER");
    }

    [Fact]
    public async Task A_cancelled_order_cannot_receive_goods()
    {
        var order = _w.ExistingOrder();
        order.Cancel(_w.Clerk, _w.Clock.Now);

        var act = () => Handler().Handle(Receive(order, Line(order, 1)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PO_NOT_RECEIVABLE");
    }

    [Fact]
    public async Task A_fully_received_order_cannot_receive_more()
    {
        var order = _w.ExistingOrder();
        await Handler().Handle(Receive(order, Line(order, 5)), default);

        var act = () => Handler().Handle(Receive(order, Line(order, 1)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PO_NOT_RECEIVABLE");
    }

    [Fact]
    public async Task An_unknown_order_is_a_400_naming_the_field_and_books_nothing()
    {
        var act = () => Handler().Handle(new RecordGoodsReceiptCommand(Guid.NewGuid(), _warehouse.Id, [new GoodsReceiptLineInput(Guid.NewGuid(), 1)]), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("PurchaseOrderId");
        _w.Stock.Pending.Should().BeEmpty();
        _w.Stock.Committed.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unknown_warehouse_is_a_400_and_never_starts_a_transaction_or_uses_up_a_number()
    {
        var order = _w.ExistingOrder();

        var act = () => Handler().Handle(new RecordGoodsReceiptCommand(order.Id, Guid.NewGuid(), [Line(order, 1)]), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("WarehouseId");
        _w.Transaction.Runs.Should().Be(0);
        _w.DocumentNumbers.GoodsReceiptCalls.Should().Be(0);
    }

    [Fact]
    public async Task An_inactive_warehouse_is_a_409()
    {
        var order = _w.ExistingOrder();
        var closed = _w.ExistingWarehouse("OLD2", active: false);

        var act = () => Handler().Handle(new RecordGoodsReceiptCommand(order.Id, closed.Id, [Line(order, 1)]), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("WAREHOUSE_INACTIVE");
        _w.Transaction.Runs.Should().Be(0);
    }

    [Fact]
    public async Task Without_a_caller_nothing_happens()
    {
        var order = _w.ExistingOrder();
        var anonymous = new RecordGoodsReceiptCommandHandler(_w.Orders, _w.Receipts, _w.DocumentNumbers, _w.Warehouses, _w.Stock, _w.Transaction, _w.Audit, _w.As(null), _w.Clock);

        var act = () => anonymous.Handle(Receive(order, Line(order, 1)), default);

        await act.Should().ThrowAsync<UnauthorizedException>();
        _w.Transaction.Runs.Should().Be(0);
    }

    // ───────────────────────────────────────── all or nothing ─────────────────────────────────────────
    [Fact]
    public async Task When_Inventory_refuses_a_line_nothing_is_kept_anywhere_and_the_error_reaches_the_caller_unchanged()
    {
        var order = _w.ExistingOrder();
        _w.Stock.FailWhen = _ => new DomainException("SERIAL_REQUIRED", "This product tracks serial numbers: a serial number is required.");   // what Inventory's Product really throws

        var act = () => Handler().Handle(Receive(order, Line(order, 5)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("SERIAL_REQUIRED");
        _w.Db.Receipts.Should().BeEmpty();
        _w.Stock.Committed.Should().BeEmpty();
        _w.Db.SaveCount.Should().Be(0);
        _w.Stock.SaveCount.Should().Be(0);
        _w.Transaction.Rollbacks.Should().Be(1);
        _w.Transaction.Commits.Should().Be(0);
    }

    [Fact]
    public async Task When_the_second_line_fails_the_first_line_is_not_kept_either()
    {
        var order = _w.ExistingOrder();
        var good = Guid.NewGuid();
        var bad = Guid.NewGuid();
        _w.Stock.FailWhen = r => r.BatchId == bad ? new NotFoundException("Batch", bad) : null;

        var act = () => Handler().Handle(Receive(order, Line(order, 2, good), Line(order, 3, bad)), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("Lines[1]");
        _w.Stock.Committed.Should().BeEmpty();
        _w.Stock.Pending.Should().BeEmpty();
        _w.Db.Receipts.Should().BeEmpty();
    }

    [Fact]
    public async Task When_the_Inventory_save_fails_AFTER_Purchasing_saved_the_receipt_goes_away_again()
    {
        // The hard case: Purchasing saves first. Without ONE transaction around both, the receipt would stay and the stock would not.
        var order = _w.ExistingOrder();
        _w.Stock.FailNextSaveWith = new ConcurrencyConflictException(new Exception("row version mismatch on StockItems"));

        var act = () => Handler().Handle(Receive(order, Line(order, 5)), default);

        await act.Should().ThrowAsync<ConcurrencyConflictException>();
        _w.Db.Receipts.Should().BeEmpty();
        _w.Db.SaveCount.Should().Be(0);
        _w.Stock.Committed.Should().BeEmpty();
        _w.Transaction.Rollbacks.Should().Be(1);
    }

    [Fact]
    public async Task When_the_Purchasing_save_fails_no_stock_is_booked()
    {
        var order = _w.ExistingOrder();
        _w.Db.ConflictOnNextSave = true;

        var act = () => Handler().Handle(Receive(order, Line(order, 5)), default);

        await act.Should().ThrowAsync<ConcurrencyConflictException>();
        _w.Stock.Committed.Should().BeEmpty();
        _w.Stock.SaveCount.Should().Be(0);
    }

    [Fact]
    public void The_command_is_retried_once_on_a_concurrency_conflict_because_two_clerks_can_race_on_one_order()
    {
        typeof(RecordGoodsReceiptCommand).GetCustomAttributes(typeof(Nexora.Application.Common.Concurrency.RetryOnConcurrencyAttribute), false).Should().HaveCount(1);
    }
}

public class RecordGoodsReceiptValidatorTests
{
    private static RecordGoodsReceiptCommand Valid() =>
        new(Guid.NewGuid(), Guid.NewGuid(), [new GoodsReceiptLineInput(Guid.NewGuid(), 1)]);

    private static IReadOnlyList<string> Fields(FluentValidation.Results.ValidationResult r) => r.Errors.Select(e => e.PropertyName).Distinct().ToList();

    [Fact]
    public void A_complete_command_is_valid() => new RecordGoodsReceiptCommandValidator().Validate(Valid()).IsValid.Should().BeTrue();

    [Fact]
    public void Empty_ids_and_no_lines_are_rejected()
    {
        var r = new RecordGoodsReceiptCommandValidator().Validate(new RecordGoodsReceiptCommand(Guid.Empty, Guid.Empty, []));

        Fields(r).Should().BeEquivalentTo(new[] { "PurchaseOrderId", "WarehouseId", "Lines" });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_line_must_receive_at_least_one_unit(int quantity)
    {
        var r = new RecordGoodsReceiptCommandValidator().Validate(Valid() with { Lines = [new GoodsReceiptLineInput(Guid.NewGuid(), quantity)] });

        Fields(r).Should().Equal("Lines[0].Quantity");
    }

    [Fact]
    public void A_receipt_has_at_most_as_many_lines_as_an_order()
    {
        var lines = Enumerable.Range(0, PurchaseOrder.MaxLines + 1).Select(_ => new GoodsReceiptLineInput(Guid.NewGuid(), 1)).ToList();

        new RecordGoodsReceiptCommandValidator().Validate(Valid() with { Lines = lines }).IsValid.Should().BeFalse();
    }
}