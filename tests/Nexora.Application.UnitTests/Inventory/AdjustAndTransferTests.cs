using FluentAssertions;

using FluentValidation;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Commands;
using Nexora.Application.UnitTests.Identity;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Application.UnitTests.Inventory;

public class AdjustStockHandlerTests
{
    private readonly InventoryWorld _w = new();
    private readonly Warehouse _main;
    private readonly Product _widget;
    private readonly Product _gadget;

    public AdjustStockHandlerTests()
    {
        _main = _w.AddWarehouse("WH-01");
        _widget = _w.AddProduct("WIDGET");
        _gadget = _w.AddProduct("GADGET");
        _w.Audit.Begin("Stock.Adjusted");                     // what the AuditBehavior does before the handler runs
    }

    private AdjustStockCommandHandler Sut(FakeCurrentUser? user = null) =>
        new(_w.Warehouses, _w.Stock, _w.Adjustments, _w.Db, _w.Audit, user ?? _w.User, _w.Clock);

    private static AdjustmentLineInput Line(Product p, int change) => new(p.Id, change, null, null);

    [Fact]
    public async Task A_valid_adjustment_changes_the_stock_stores_the_document_and_saves_exactly_once()
    {
        _w.Shelve(_widget, _main, 10);

        var dto = await Sut().Handle(new AdjustStockCommand(_main.Id, "count correction", [Line(_widget, -3), Line(_gadget, 20)]), default);

        dto.ReasonCode.Should().Be("COUNT_CORRECTION");
        dto.AdjustedByUserId.Should().Be(InventoryWorld.Caller);
        dto.Lines.Should().HaveCount(2);
        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(7);
        _w.Db.OnHand(_gadget.Id, _main.Id).Should().Be(20);
        _w.Db.Adjustments.Should().HaveCount(1);
        _w.Db.SaveCount.Should().Be(1);
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task Every_movement_of_the_document_points_back_at_it()
    {
        var dto = await Sut().Handle(new AdjustStockCommand(_main.Id, "FOUND", [Line(_widget, 5), Line(_gadget, 6)]), default);

        _w.Db.Movements.Should().HaveCount(2);
        _w.Db.Movements.Should().OnlyContain(m => m.ReferenceType == "StockAdjustment" && m.ReferenceId == dto.Id);
    }

    [Fact]
    public async Task The_document_is_audited_as_one_row_with_its_lines_and_the_actor()
    {
        var dto = await Sut().Handle(new AdjustStockCommand(_main.Id, "FOUND", [Line(_widget, 5), Line(_gadget, 6)]), default);

        var record = _w.Audit.Explicit.Should().ContainSingle(r => true).Subject;
        record.Action.Should().Be("Stock.Adjusted");
        record.EntityType.Should().Be("StockAdjustment");
        record.EntityId.Should().Be(dto.Id.ToString());
        record.ActorId.Should().Be(InventoryWorld.Caller);
        record.NewValues.Should().NotBeNull();
    }

    [Fact]
    public async Task A_short_line_is_a_409_that_names_the_line_and_nothing_at_all_is_committed()
    {
        _w.Shelve(_widget, _main, 10);
        _w.Shelve(_gadget, _main, 2);

        // line 0 is fine, line 1 asks for 5 of a product with 2: the whole document must fail, including line 0
        var act = () => Sut().Handle(new AdjustStockCommand(_main.Id, "DAMAGED", [Line(_widget, -4), Line(_gadget, -5)]), default);

        var ex = (await act.Should().ThrowAsync<InsufficientStockException>()).Which;
        ex.Details!.Select(d => d.Field).Should().Equal("lines[1].quantityChange");
        ex.Available.Should().Be(2);
        _w.Db.SaveCount.Should().Be(0);
        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(10, "line 0 was only ever a pending change");
        _w.Db.Adjustments.Should().BeEmpty();
    }

    [Fact]
    public async Task A_product_that_does_not_exist_is_a_400_on_that_line()
    {
        var act = () => Sut().Handle(new AdjustStockCommand(_main.Id, "FOUND", [new AdjustmentLineInput(Guid.NewGuid(), 1, null, null)]), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("Lines[0]");
    }

    [Fact]
    public async Task A_warehouse_that_does_not_exist_is_a_400_on_warehouseId()
    {
        var act = () => Sut().Handle(new AdjustStockCommand(Guid.NewGuid(), "FOUND", [Line(_widget, 1)]), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("WarehouseId");
    }

    [Fact]
    public async Task An_inactive_warehouse_cannot_receive_or_release_stock()
    {
        var closed = _w.AddWarehouse("WH-OLD", active: false);

        var act = () => Sut().Handle(new AdjustStockCommand(closed.Id, "FOUND", [Line(_widget, 1)]), default);

        var ex = (await act.Should().ThrowAsync<ConflictException>()).Which;
        ex.Code.Should().Be("WAREHOUSE_INACTIVE");
        ex.Details!.Select(d => d.Field).Should().Equal("WarehouseId");
    }

    [Fact]
    public async Task The_same_product_twice_on_one_document_is_refused_before_any_stock_moves()
    {
        var act = () => Sut().Handle(new AdjustStockCommand(_main.Id, "FOUND", [Line(_widget, 1), Line(_widget, 2)]), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("ADJUSTMENT_DUPLICATE_LINE");
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task Without_a_caller_there_is_no_adjustment()
    {
        var act = () => Sut(new FakeCurrentUser(null)).Handle(new AdjustStockCommand(_main.Id, "FOUND", [Line(_widget, 1)]), default);

        (await act.Should().ThrowAsync<UnauthorizedException>()).Which.Code.Should().Be("UNAUTHORIZED");
    }
}

public class TransferStockHandlerTests
{
    private readonly InventoryWorld _w = new();
    private readonly Warehouse _main;
    private readonly Warehouse _branch;
    private readonly Product _widget;

    public TransferStockHandlerTests()
    {
        _main = _w.AddWarehouse("WH-01");
        _branch = _w.AddWarehouse("WH-02");
        _widget = _w.AddProduct("WIDGET");
        _w.Audit.Begin("Stock.Transferred");
    }

    private TransferStockCommandHandler Sut() => new(_w.Warehouses, _w.Stock, _w.Transfers, _w.Db, _w.Audit, _w.User, _w.Clock);

    [Fact]
    public async Task A_transfer_moves_the_stock_completes_in_the_same_request_and_is_audited()
    {
        _w.Shelve(_widget, _main, 10);

        var dto = await Sut().Handle(new TransferStockCommand(_main.Id, _branch.Id, [new TransferLineInput(_widget.Id, 4, null, null)]), default);

        dto.Status.Should().Be("Completed");
        dto.CompletedAtUtc.Should().NotBeNull();
        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(6);
        _w.Db.OnHand(_widget.Id, _branch.Id).Should().Be(4);
        _w.Db.SaveCount.Should().Be(1);
        _w.Audit.Explicit.Should().ContainSingle(r => r.EntityType == "StockTransfer" && r.EntityId == dto.Id.ToString());
        _w.AssertLedgerMatchesBalances();
    }

    [Fact]
    public async Task A_short_line_is_a_409_that_names_the_line_and_leaves_both_warehouses_untouched()
    {
        _w.Shelve(_widget, _main, 3);

        var act = () => Sut().Handle(new TransferStockCommand(_main.Id, _branch.Id, [new TransferLineInput(_widget.Id, 9, null, null)]), default);

        var ex = (await act.Should().ThrowAsync<InsufficientStockException>()).Which;
        ex.Details!.Select(d => d.Field).Should().Equal("lines[0].quantity");
        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(3);
        _w.Db.OnHand(_widget.Id, _branch.Id).Should().Be(0);
        _w.Db.Transfers.Should().BeEmpty();
    }

    [Fact]
    public async Task A_destination_that_is_closed_is_a_409_on_toWarehouseId()
    {
        var closed = _w.AddWarehouse("WH-OLD", active: false);
        _w.Shelve(_widget, _main, 10);

        var act = () => Sut().Handle(new TransferStockCommand(_main.Id, closed.Id, [new TransferLineInput(_widget.Id, 1, null, null)]), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Details!.Select(d => d.Field).Should().Equal("ToWarehouseId");
    }

    [Fact]
    public async Task A_transfer_to_the_same_warehouse_is_refused_by_the_domain_even_without_the_validator()
    {
        var act = () => Sut().Handle(new TransferStockCommand(_main.Id, _main.Id, [new TransferLineInput(_widget.Id, 1, null, null)]), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("TRANSFER_SAME_WAREHOUSE");
    }
}