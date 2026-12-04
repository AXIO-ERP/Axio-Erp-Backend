using System.Net;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Common;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// Design 7.2 and 5.3. Reservation has NO HTTP endpoint: Sales (Week 7) will call IStockReservationService in-process.
/// These tests call it exactly the way Sales will: through a fresh DI scope, then commit with the module's unit of work.
/// Sellable = OnHand - Reserved; a reservation never deducts; reserved stock can be neither removed nor transferred.
/// </summary>
[Collection("api")]
public sealed class ReservationTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;
    private HttpClient Http => _desk.Http;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    private Task ReserveAsync(Guid product, Guid warehouse, int quantity, Guid? orderId = null) =>
        factory.InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<IStockReservationService>().ReserveAsync(product, warehouse, quantity, "SalesOrder", orderId ?? Guid.NewGuid(), CancellationToken.None);
            await sp.GetRequiredService<IInventoryUnitOfWork>().SaveChangesAsync(CancellationToken.None);   // the CALLER owns the transaction
            return true;
        });

    private Task ReleaseAsync(Guid product, Guid warehouse, int quantity, Guid orderId) =>
        factory.InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<IStockReservationService>().ReleaseAsync(product, warehouse, quantity, "SalesOrder", orderId, CancellationToken.None);
            await sp.GetRequiredService<IInventoryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
            return true;
        });

    [Fact]
    public async Task Reserving_changes_sellable_but_not_on_hand_and_writes_a_reservation_row()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 10);
        var order = Guid.NewGuid();

        await ReserveAsync(product, warehouse, 4, order);

        (await _desk.LevelAsync(product, warehouse)).Should().Be(new StockLevel(OnHand: 10, Reserved: 4, Sellable: 6));
        var reservation = (await _desk.MovementsAsync(product, warehouse)).Single(m => m.GetProperty("movementType").GetString() == "Reservation");
        reservation.GetProperty("quantity").GetInt32().Should().Be(4);
        reservation.GetProperty("referenceType").GetString().Should().Be("SalesOrder");
        reservation.GetProperty("referenceId").GetGuid().Should().Be(order);

        await ReleaseAsync(product, warehouse, 4, order);
        (await _desk.LevelAsync(product, warehouse)).Should().Be(new StockLevel(10, 0, 10));

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task You_cannot_reserve_more_than_is_sellable()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 3);
        await ReserveAsync(product, warehouse, 2);

        var act = () => ReserveAsync(product, warehouse, 2);                                  // only 1 is sellable

        var ex = (await act.Should().ThrowAsync<InsufficientStockException>()).Which;
        ex.Requested.Should().Be(2);
        ex.Available.Should().Be(1);
        (await _desk.LevelAsync(product, warehouse)).Reserved.Should().Be(2);
    }

    [Fact]
    public async Task A_discontinued_product_cannot_be_reserved()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 3);
        (await Http.PostAsync($"/api/v1/products/{product}/deactivate", null)).EnsureSuccessStatusCode();

        var act = () => ReserveAsync(product, warehouse, 1);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PRODUCT_NOT_SELLABLE");
    }

    [Fact]
    public async Task Reserved_stock_cannot_be_adjusted_away_or_transferred()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 10);
        await ReserveAsync(product, north, 4);                                                // 4 are promised to an order

        var tooMuch = await _desk.AdjustAsync(north, "LOST", new Line(product, -7));          // only 6 are free
        tooMuch.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await tooMuch.ErrorCodeAsync()).Should().Be("INSUFFICIENT_STOCK");

        var transfer = await _desk.TransferAsync(north, south, new Line(product, 7));
        transfer.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await _desk.AdjustAsync(north, "LOST", new Line(product, -6))).StatusCode.Should().Be(HttpStatusCode.Created);   // exactly the free part
        (await _desk.LevelAsync(product, north)).Should().Be(new StockLevel(OnHand: 4, Reserved: 4, Sellable: 0));

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_warehouse_holding_only_reserved_stock_still_cannot_be_closed()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 2);
        await ReserveAsync(product, warehouse, 2);

        var response = await Http.PostAsync($"/api/v1/warehouses/{warehouse}/deactivate", null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ErrorCodeAsync()).Should().Be("WAREHOUSE_HAS_STOCK");
    }

    [Fact]
    public async Task Nothing_in_the_API_reserves_stock()
    {
        var response = await Http.PostAsync("/api/v1/inventory/reservations", null);

        response.StatusCode.Should().BeOneOf(new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
    }
}