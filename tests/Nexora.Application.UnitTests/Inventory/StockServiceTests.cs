using FluentAssertions;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Application.UnitTests.Inventory;

public class StockServiceTests
{
    private readonly InventoryWorld _w = new();
    private readonly Warehouse _main;
    private readonly Warehouse _second;
    private readonly Product _widget;

    public StockServiceTests()
    {
        _main = _w.AddWarehouse("WH-01");
        _second = _w.AddWarehouse("WH-02");
        _widget = _w.AddProduct("WIDGET");
    }

    private static StockMovementRequest Req(Product p, Warehouse w, int qty, Guid? batch = null, Guid? serial = null, Guid? reference = null) =>
        new(p.Id, w.Id, qty, batch, serial, "StockAdjustment", reference ?? Guid.NewGuid());

    private Task Adjust(Product p, Warehouse w, int qty, Guid? batch = null, Guid? serial = null) => _w.Stock.AdjustAsync(Req(p, w, qty, batch, serial), default);
    private Task Save() => _w.Db.SaveChangesAsync();

    // ── adjustments ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_first_positive_adjustment_creates_the_stock_row_lazily_and_writes_one_movement()
    {
        _w.Db.Rows.Should().BeEmpty("design 7.1: a StockItem exists only once stock has arrived");
        var reference = Guid.NewGuid();

        await _w.Stock.AdjustAsync(Req(_widget, _main, 25, reference: reference), default);
        await Save();

        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(25);
        var movement = _w.Db.Movements.Should().ContainSingle(m => true).Subject;
        movement.MovementType.Should().Be(MovementType.Adjustment);
        movement.Quantity.Should().Be(25);
        movement.ReferenceType.Should().Be("StockAdjustment");
        movement.ReferenceId.Should().Be(reference);
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task A_negative_adjustment_takes_stock_out_and_the_ledger_records_it_signed()
    {
        _w.Shelve(_widget, _main, 10);

        await Adjust(_widget, _main, -4);
        await Save();

        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(6);
        _w.Db.Movements.Last().Quantity.Should().Be(-4);
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task Taking_out_more_than_is_there_is_a_409_that_says_how_much_was_available_and_changes_nothing()
    {
        _w.Shelve(_widget, _main, 3);

        var act = () => Adjust(_widget, _main, -5);

        var ex = (await act.Should().ThrowAsync<InsufficientStockException>()).Which;
        ex.Code.Should().Be("INSUFFICIENT_STOCK");
        ex.Requested.Should().Be(5);
        ex.Available.Should().Be(3);
        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(3);
    }

    [Fact]
    public async Task Taking_stock_out_of_a_warehouse_that_never_had_any_is_also_insufficient_stock()
    {
        var act = () => Adjust(_widget, _second, -1);

        (await act.Should().ThrowAsync<InsufficientStockException>()).Which.Available.Should().Be(0);
    }

    [Fact]
    public async Task Reserved_units_are_not_available_to_take_out()
    {
        _w.Shelve(_widget, _main, 10);
        await _w.Stock.ReserveAsync(_widget.Id, _main.Id, 8, "SalesOrder", Guid.NewGuid(), default);
        await Save();

        var act = () => Adjust(_widget, _main, -5);          // only 2 are sellable: 10 on hand - 8 promised

        (await act.Should().ThrowAsync<InsufficientStockException>()).Which.Available.Should().Be(2);
    }

    [Fact]
    public async Task An_unknown_product_is_a_404()
    {
        var act = () => _w.Stock.AdjustAsync(new StockMovementRequest(Guid.NewGuid(), _main.Id, 1, null, null, "StockAdjustment", Guid.NewGuid()), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    // ── tracking rules (design 7.4) ────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_batch_tracked_product_must_name_the_batch_on_every_movement()
    {
        var milk = _w.AddProduct("MILK", batches: true);

        var act = () => Adjust(milk, _main, 10);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("BATCH_REQUIRED");
    }

    [Fact]
    public async Task A_plain_product_cannot_be_given_a_batch()
    {
        var batch = _w.AddBatch(_w.AddProduct("OTHER", batches: true));

        var act = () => Adjust(_widget, _main, 10, batch: batch.Id);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("BATCH_NOT_TRACKED");
    }

    [Fact]
    public async Task A_batch_that_belongs_to_another_product_is_not_found()
    {
        var milk = _w.AddProduct("MILK", batches: true);
        var cheese = _w.AddProduct("CHEESE", batches: true);
        var cheeseBatch = _w.AddBatch(cheese, "C-1");

        var act = () => Adjust(milk, _main, 10, batch: cheeseBatch.Id);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Batch_stock_is_checked_per_batch_even_when_the_warehouse_has_enough_in_total()
    {
        var milk = _w.AddProduct("MILK", batches: true);
        var b1 = _w.AddBatch(milk, "B-1");
        var b2 = _w.AddBatch(milk, "B-2");
        _w.Shelve(milk, _main, 5, batchId: b1.Id);
        _w.Shelve(milk, _main, 50, batchId: b2.Id);

        var act = () => Adjust(milk, _main, -10, batch: b1.Id);      // 55 on hand, but only 5 of batch B-1

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("BATCH_QUANTITY_INSUFFICIENT");
    }

    [Fact]
    public async Task A_serial_line_moves_exactly_one_unit()
    {
        var phone = _w.AddProduct("PHONE", serials: true);
        var serial = _w.AddSerial(phone, "SN-1");

        var act = () => Adjust(phone, _main, 2, serial: serial.Id);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("SERIAL_QUANTITY_INVALID");
    }

    [Fact]
    public async Task The_same_serial_cannot_arrive_twice()
    {
        var phone = _w.AddProduct("PHONE", serials: true);
        var serial = _w.AddSerial(phone, "SN-1");
        await Adjust(phone, _main, 1, serial: serial.Id);
        await Save();

        var act = () => Adjust(phone, _second, 1, serial: serial.Id);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("SERIAL_ALREADY_IN_STOCK");
    }

    [Fact]
    public async Task A_serial_can_only_leave_the_warehouse_it_is_in()
    {
        var phone = _w.AddProduct("PHONE", serials: true);
        var inMain = _w.AddSerial(phone, "SN-1");
        var inSecond = _w.AddSerial(phone, "SN-2");
        _w.Shelve(phone, _main, 1, serialId: inMain.Id);
        _w.Shelve(phone, _second, 1, serialId: inSecond.Id);

        // The second warehouse HAS a phone, so the stock-row check passes. The ledger knows it is not THIS phone.
        var act = () => Adjust(phone, _second, -1, serial: inMain.Id);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("SERIAL_NOT_IN_WAREHOUSE");
    }

    // ── transfers ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_transfer_line_writes_two_opposite_movements_that_share_the_transfer_id()
    {
        _w.Shelve(_widget, _main, 10);
        var transferId = Guid.NewGuid();

        await _w.Stock.TransferAsync(transferId, _main.Id, _second.Id, new TransferLineInput(_widget.Id, 4, null, null), default);
        await Save();

        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(6);
        _w.Db.OnHand(_widget.Id, _second.Id).Should().Be(4);

        var legs = _w.Db.Movements.Where(m => m.ReferenceId == transferId).ToList();
        legs.Should().HaveCount(2);
        legs.Sum(m => m.Quantity).Should().Be(0, "stock is neither created nor destroyed by a transfer");
        legs.Should().OnlyContain(m => m.MovementType == MovementType.Transfer && m.ReferenceType == "StockTransfer");
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task A_transfer_cannot_take_stock_that_is_already_promised_to_someone()
    {
        _w.Shelve(_widget, _main, 10);
        await _w.Stock.ReserveAsync(_widget.Id, _main.Id, 7, "SalesOrder", Guid.NewGuid(), default);
        await Save();

        var act = () => _w.Stock.TransferAsync(Guid.NewGuid(), _main.Id, _second.Id, new TransferLineInput(_widget.Id, 4, null, null), default);

        (await act.Should().ThrowAsync<InsufficientStockException>()).Which.Available.Should().Be(3);
    }

    [Fact]
    public async Task A_serial_can_be_transferred_even_though_it_is_still_in_stock_at_the_source_until_the_commit()
    {
        var phone = _w.AddProduct("PHONE", serials: true);
        var serial = _w.AddSerial(phone, "SN-1");
        _w.Shelve(phone, _main, 1, serialId: serial.Id);

        await _w.Stock.TransferAsync(Guid.NewGuid(), _main.Id, _second.Id, new TransferLineInput(phone.Id, 1, null, serial.Id), default);
        await Save();

        _w.Db.OnHand(phone.Id, _main.Id).Should().Be(0);
        _w.Db.OnHand(phone.Id, _second.Id).Should().Be(1);
        (await _w.Ledger.GetBalanceAsync(phone.Id, _second.Id, null, serial.Id, default)).Should().Be(1);
    }

    [Fact]
    public async Task Two_lines_for_the_same_product_and_warehouse_reach_one_stock_row()
    {
        var milk = _w.AddProduct("MILK", batches: true);
        var b1 = _w.AddBatch(milk, "B-1");
        var b2 = _w.AddBatch(milk, "B-2");

        await Adjust(milk, _main, 5, batch: b1.Id);
        await Adjust(milk, _main, 7, batch: b2.Id);          // the first row is created but NOT saved yet: the second line must find it
        await Save();

        _w.Db.Rows.Should().HaveCount(1);
        _w.Db.OnHand(milk.Id, _main.Id).Should().Be(12);
        _w.AssertLedgerMatchesBalances();
    }

    // ── reservations (design 7.3) ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reserving_lowers_what_is_sellable_but_does_not_touch_what_is_on_hand()
    {
        _w.Shelve(_widget, _main, 10);
        var order = Guid.NewGuid();

        await _w.Stock.ReserveAsync(_widget.Id, _main.Id, 6, "SalesOrder", order, default);
        await Save();

        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(10);
        _w.Db.Reserved(_widget.Id, _main.Id).Should().Be(6);
        var movement = _w.Db.Movements.Last();
        movement.MovementType.Should().Be(MovementType.Reservation);
        movement.ReferenceType.Should().Be("SalesOrder");
        movement.ReferenceId.Should().Be(order);
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task Reserving_more_than_is_sellable_is_insufficient_stock()
    {
        _w.Shelve(_widget, _main, 10);
        await _w.Stock.ReserveAsync(_widget.Id, _main.Id, 6, "SalesOrder", Guid.NewGuid(), default);
        await Save();

        var act = () => _w.Stock.ReserveAsync(_widget.Id, _main.Id, 5, "SalesOrder", Guid.NewGuid(), default);

        (await act.Should().ThrowAsync<InsufficientStockException>()).Which.Available.Should().Be(4);
    }

    [Fact]
    public async Task An_inactive_product_cannot_be_reserved()
    {
        _w.Shelve(_widget, _main, 10);
        _widget.Deactivate(_w.Clock.Now, InventoryWorld.Caller);

        var act = () => _w.Stock.ReserveAsync(_widget.Id, _main.Id, 1, "SalesOrder", Guid.NewGuid(), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PRODUCT_NOT_SELLABLE");
    }

    [Fact]
    public async Task Releasing_gives_the_promise_back_even_for_a_product_discontinued_in_the_meantime()
    {
        _w.Shelve(_widget, _main, 10);
        await _w.Stock.ReserveAsync(_widget.Id, _main.Id, 6, "SalesOrder", Guid.NewGuid(), default);
        await Save();
        _widget.Deactivate(_w.Clock.Now, InventoryWorld.Caller);

        await _w.Stock.ReleaseAsync(_widget.Id, _main.Id, 6, "SalesOrder", Guid.NewGuid(), default);
        await Save();

        _w.Db.Reserved(_widget.Id, _main.Id).Should().Be(0);
        _w.Db.Movements.Last().MovementType.Should().Be(MovementType.ReservationRelease);
        _w.Db.Movements.Last().Quantity.Should().Be(-6);
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task Releasing_more_than_is_reserved_is_refused()
    {
        _w.Shelve(_widget, _main, 10);

        var act = () => _w.Stock.ReleaseAsync(_widget.Id, _main.Id, 1, "SalesOrder", Guid.NewGuid(), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("RESERVATION_EXCEEDS_RESERVED");
    }

    // ── the invariant, by brute force ──────────────────────────────────────────────────────────

    [Fact]
    public async Task After_any_mix_of_operations_the_balances_never_go_negative_and_always_equal_the_ledger()
    {
        var other = _w.AddProduct("GADGET");
        Product[] products = [_widget, other];
        Warehouse[] warehouses = [_main, _second];
        var random = new Random(20260301);
        int accepted = 0, refused = 0;

        for (var step = 0; step < 1_500; step++)
        {
            var product = products[random.Next(products.Length)];
            var from = warehouses[random.Next(warehouses.Length)];
            var to = warehouses[1 - Array.IndexOf(warehouses, from)];
            var amount = random.Next(1, 9);

            try
            {
                switch (random.Next(5))
                {
                    case 0: await Adjust(product, from, amount); break;
                    case 1: await Adjust(product, from, -amount); break;
                    case 2: await _w.Stock.TransferAsync(Guid.NewGuid(), from.Id, to.Id, new TransferLineInput(product.Id, amount, null, null), default); break;
                    case 3: await _w.Stock.ReserveAsync(product.Id, from.Id, amount, "SalesOrder", Guid.NewGuid(), default); break;
                    default: await _w.Stock.ReleaseAsync(product.Id, from.Id, amount, "SalesOrder", Guid.NewGuid(), default); break;
                }

                await Save();
                accepted++;
            }
            catch (Exception ex) when (ex is InsufficientStockException or DomainException)
            {
                _w.Db.DiscardChanges();                       // what the retry behavior (and the end of the request) does for a failed command
                refused++;
            }
        }

        accepted.Should().BeGreaterThan(300);
        refused.Should().BeGreaterThan(100);
        _w.Db.Rows.Values.Should().OnlyContain(r => r.OnHand >= 0 && r.Reserved >= 0 && r.Reserved <= r.OnHand);
        _w.AssertLedgerMatchesBalances();
    }
}