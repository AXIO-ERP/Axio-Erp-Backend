using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Commands;
using Nexora.Domain.Inventory;

namespace Nexora.Application.UnitTests.Inventory;

/// <summary>
/// Design 7.4: "two simultaneous requests for the last unit: one succeeds, the other gets a 409, retried once on conflict".
/// The fake database raises exactly the conflicts SQL Server would: a RowVersion that moved, a unique key that now exists.
/// </summary>
public class ConcurrencyRetryTests
{
    private readonly InventoryWorld _w = new();
    private readonly Warehouse _main;
    private readonly Product _widget;

    public ConcurrencyRetryTests()
    {
        _main = _w.AddWarehouse("WH-01");
        _widget = _w.AddProduct("WIDGET");
        _w.Audit.Begin("Stock.Adjusted");
    }

    private Task<StockAdjustmentDto> Run(int change)
    {
        var handler = new AdjustStockCommandHandler(_w.Warehouses, _w.Stock, _w.Adjustments, _w.Db, _w.Audit, _w.User, _w.Clock);
        var behavior = new ConcurrencyRetryBehavior<AdjustStockCommand, StockAdjustmentDto>(
            [_w.Db], _w.Audit, NullLogger<ConcurrencyRetryBehavior<AdjustStockCommand, StockAdjustmentDto>>.Instance);

        var command = new AdjustStockCommand(_main.Id, "DAMAGED", [new AdjustmentLineInput(_widget.Id, change, null, null)]);
        return behavior.Handle(command, () => handler.Handle(command, default), default);
    }

    [Fact]
    public async Task A_lost_race_is_retried_once_from_fresh_data_and_then_succeeds()
    {
        _w.Shelve(_widget, _main, 10);
        _w.Db.RivalCommitOnNextSave = () => _w.Db.RivalSetsStock(_widget.Id, _main.Id, onHand: 20);   // someone restocked meanwhile

        await Run(-8);

        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(12, "the retry started from the 20 the rival committed, not from the stale 10");
        _w.Db.DiscardCount.Should().Be(1);
        _w.Db.SaveCount.Should().Be(1);
        _w.Db.Movements.Where(m => m.ReferenceType == "StockAdjustment").Should().HaveCount(1, "the failed attempt wrote nothing");
    }

    [Fact]
    public async Task When_the_rival_took_the_stock_the_retry_ends_in_insufficient_stock_not_in_a_vague_conflict()
    {
        _w.Shelve(_widget, _main, 10);
        _w.Db.RivalCommitOnNextSave = () => _w.Db.RivalSetsStock(_widget.Id, _main.Id, onHand: 5);    // the last units were sold

        var act = () => Run(-8);

        var ex = (await act.Should().ThrowAsync<InsufficientStockException>()).Which;
        ex.Available.Should().Be(5);
        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(5);
    }

    [Fact]
    public async Task Losing_twice_surfaces_a_409_conflict_instead_of_looping()
    {
        _w.Shelve(_widget, _main, 10);
        void Rival()
        {
            _w.Db.RivalSetsStock(_widget.Id, _main.Id, onHand: _w.Db.OnHand(_widget.Id, _main.Id) + 1);
            _w.Db.RivalCommitOnNextSave = Rival;               // and again on the retry
        }
        _w.Db.RivalCommitOnNextSave = Rival;

        var act = () => Run(-1);

        (await act.Should().ThrowAsync<ConcurrencyConflictException>()).Which.Code.Should().Be("CONCURRENCY_CONFLICT");
        _w.Db.DiscardCount.Should().Be(1, "exactly one retry (design 7.4)");
    }

    [Fact]
    public async Task Two_requests_creating_the_very_first_stock_row_both_end_up_counted()
    {
        // No StockItem exists. A rival creates it between our load and our save: our INSERT hits the unique key.
        _w.Db.RivalCommitOnNextSave = () => _w.Db.RivalSetsStock(_widget.Id, _main.Id, onHand: 3);

        await Run(5);

        _w.Db.OnHand(_widget.Id, _main.Id).Should().Be(8);
    }

    [Fact]
    public async Task The_audit_records_of_the_failed_attempt_are_dropped_so_the_document_is_audited_once()
    {
        _w.Shelve(_widget, _main, 10);
        _w.Db.RivalCommitOnNextSave = () => _w.Db.RivalSetsStock(_widget.Id, _main.Id, onHand: 20);

        await Run(-1);

        _w.Audit.Explicit.Should().HaveCount(1);
    }

    [RetryOnConcurrency] private sealed record Retrying : MediatR.IRequest<string>;
    private sealed record NotRetrying : MediatR.IRequest<string>;

    [Fact]
    public async Task Only_commands_marked_for_retry_are_retried()
    {
        var calls = 0;
        MediatR.RequestHandlerDelegate<string> failing = () => { calls++; throw new ConcurrencyConflictException(new Exception("x")); };

        var plain = new ConcurrencyRetryBehavior<NotRetrying, string>([_w.Db], _w.Audit, NullLogger<ConcurrencyRetryBehavior<NotRetrying, string>>.Instance);
        await FluentActions.Awaiting(() => plain.Handle(new NotRetrying(), failing, default)).Should().ThrowAsync<ConcurrencyConflictException>();
        calls.Should().Be(1);

        calls = 0;
        var marked = new ConcurrencyRetryBehavior<Retrying, string>([_w.Db], _w.Audit, NullLogger<ConcurrencyRetryBehavior<Retrying, string>>.Instance);
        await FluentActions.Awaiting(() => marked.Handle(new Retrying(), failing, default)).Should().ThrowAsync<ConcurrencyConflictException>();
        calls.Should().Be(2, "one attempt plus one retry");
    }

    [Fact]
    public async Task Errors_that_are_not_races_are_never_retried()
    {
        var calls = 0;
        MediatR.RequestHandlerDelegate<string> failing = () => { calls++; throw new ConflictException("PRODUCT_SKU_EXISTS", "taken"); };
        var marked = new ConcurrencyRetryBehavior<Retrying, string>([_w.Db], _w.Audit, NullLogger<ConcurrencyRetryBehavior<Retrying, string>>.Instance);

        await FluentActions.Awaiting(() => marked.Handle(new Retrying(), failing, default)).Should().ThrowAsync<ConflictException>();

        calls.Should().Be(1);
        _w.Db.DiscardCount.Should().Be(0);
    }
}