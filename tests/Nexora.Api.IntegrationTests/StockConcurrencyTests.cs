using System.Net;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory.Abstractions;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// Design 7.4 and 27: "two simultaneous requests for the last unit: exactly one wins; the loser is retried once and then
/// gets a 409". These tests fire REAL parallel requests at a REAL SQL Server, so the RowVersion check, the retry behaviour
/// and the CHECK constraints are all proven together. They assert INVARIANTS (never oversold, ledger adds up, losers get 409
/// and never 500), not an exact number of winners, because who wins a race is up to the database.
/// </summary>
[Collection("api")]
public sealed class StockConcurrencyTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    private static readonly string[] LoserCodes = ["INSUFFICIENT_STOCK", "CONCURRENCY_CONFLICT"];

    private static async Task AssertEveryLoserIsAPolite409Async(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, "a lost race is a 409, never a 500 (design 14.7)");
            (await response.ErrorCodeAsync()).Should().BeOneOf(LoserCodes);
        }
    }

    [Fact]
    public async Task Two_buyers_of_the_last_unit_exactly_one_wins_and_the_loser_gets_a_409()
    {
        for (var round = 0; round < 5; round++)
        {
            var warehouse = await _desk.NewWarehouseAsync();
            var product = await _desk.NewProductAsync();
            await _desk.StockAsync(product, warehouse, 1);

            var responses = await Task.WhenAll(
                _desk.AdjustAsync(warehouse, "SOLD", new Line(product, -1)),
                _desk.AdjustAsync(warehouse, "SOLD", new Line(product, -1)));

            responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1, $"round {round}: one unit, one winner");
            await AssertEveryLoserIsAPolite409Async(responses);
            (await _desk.LevelAsync(product, warehouse)).OnHand.Should().Be(0);
        }

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Two_buyers_of_two_units_both_win_because_the_loser_is_retried_once()
    {
        for (var round = 0; round < 5; round++)
        {
            var warehouse = await _desk.NewWarehouseAsync();
            var product = await _desk.NewProductAsync();
            await _desk.StockAsync(product, warehouse, 2);

            var responses = await Task.WhenAll(
                _desk.AdjustAsync(warehouse, "SOLD", new Line(product, -1)),
                _desk.AdjustAsync(warehouse, "SOLD", new Line(product, -1)));

            responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Created, $"round {round}: the loser re-reads the row and succeeds");
            (await _desk.LevelAsync(product, warehouse)).OnHand.Should().Be(0);
        }

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Twenty_parallel_withdrawals_from_five_units_never_oversell()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 5);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => _desk.AdjustAsync(warehouse, "SOLD", new Line(product, -1))));

        var winners = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        winners.Should().BeInRange(1, 5);                                               // at least one wins, never more than the stock
        await AssertEveryLoserIsAPolite409Async(responses);

        var level = await _desk.LevelAsync(product, warehouse);
        level.OnHand.Should().Be(5 - winners, "every winner took exactly one unit and every loser took none");
        level.OnHand.Should().BeGreaterThanOrEqualTo(0);
        (await _desk.MovementsAsync(product, warehouse)).Should().HaveCount(1 + winners);   // the stock-in plus one row per winner

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Parallel_transfers_in_opposite_directions_never_create_or_lose_a_unit()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 50);
        await _desk.StockAsync(product, south, 50);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => _desk.TransferAsync(north, south, new Line(product, 1)))
            .Concat(Enumerable.Range(0, 10).Select(_ => _desk.TransferAsync(south, north, new Line(product, 1)))));

        responses.Where(r => (int)r.StatusCode >= 500).Should().BeEmpty("a deadlock or a lost race must surface as a retry or a 409, never a 500");
        await AssertEveryLoserIsAPolite409Async(responses);

        var total = (await _desk.LevelAsync(product, north)).OnHand + (await _desk.LevelAsync(product, south)).OnHand;
        total.Should().Be(100, "a transfer moves units, it never creates or destroys them");

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Parallel_reservations_of_the_last_unit_exactly_one_wins()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 1);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => TryReserveAsync(product, warehouse)));

        results.Count(r => r is null).Should().Be(1, "one unit can be promised to one order");
        results.Where(r => r is not null).Should().OnlyContain(r => r is ConflictException, "the loser is told 'conflict' (409), nothing else");
        (await _desk.LevelAsync(product, warehouse)).Should().Be(new StockLevel(OnHand: 1, Reserved: 1, Sellable: 0));

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Parallel_reservations_never_promise_more_than_is_sellable()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 3);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => TryReserveAsync(product, warehouse)));

        var winners = results.Count(r => r is null);
        winners.Should().BeInRange(1, 3);
        results.Where(r => r is not null).Should().OnlyContain(r => r is ConflictException);

        var level = await _desk.LevelAsync(product, warehouse);
        level.Reserved.Should().Be(winners);
        level.Sellable.Should().Be(3 - winners);
        level.OnHand.Should().Be(3);                                                    // reserving never deducts

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    /// <summary>Reserve one unit the way Sales will, in its own scope and transaction. Returns null on success, or the exception that stopped it.</summary>
    private async Task<Exception?> TryReserveAsync(Guid product, Guid warehouse)
    {
        try
        {
            await factory.InScopeAsync(async sp =>
            {
                await sp.GetRequiredService<IStockReservationService>().ReserveAsync(product, warehouse, 1, "SalesOrder", Guid.NewGuid(), CancellationToken.None);
                await sp.GetRequiredService<IInventoryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
                return true;
            });
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }
}