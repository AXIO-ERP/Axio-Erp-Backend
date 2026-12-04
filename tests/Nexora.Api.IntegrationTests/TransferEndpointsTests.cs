using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

/// <summary>Design 7.3: a transfer is a pair of movements in one transaction, and it completes at once (🟧 no in-transit state in Week 3).</summary>
[Collection("api")]
public sealed class TransferEndpointsTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;
    private HttpClient Http => _desk.Http;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task A_transfer_moves_stock_writes_two_ledger_rows_and_is_completed()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 10);

        var response = await _desk.TransferAsync(north, south, new Line(product, 3));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        var transfer = (await response.ReadJsonAsync()).GetProperty("data");
        transfer.GetProperty("status").GetString().Should().Be("Completed");
        transfer.GetProperty("createdByUserId").GetGuid().Should().Be(_desk.UserId);
        var transferId = transfer.GetProperty("id").GetGuid();

        (await _desk.LevelAsync(product, north)).OnHand.Should().Be(7);
        (await _desk.LevelAsync(product, south)).OnHand.Should().Be(3);

        // Both legs name the SAME document, one leaves and one arrives.
        var legs = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/movements?referenceType=StockTransfer&referenceId={transferId}");
        var rows = legs.GetProperty("data").EnumerateArray().ToList();
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.GetProperty("movementType").GetString() == "Transfer");
        rows.Where(r => r.GetProperty("warehouseId").GetGuid() == north).Should().ContainSingle().Which.GetProperty("quantity").GetInt32().Should().Be(-3);
        rows.Where(r => r.GetProperty("warehouseId").GetGuid() == south).Should().ContainSingle().Which.GetProperty("quantity").GetInt32().Should().Be(3);

        var read = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/transfers/{transferId}");
        read.GetProperty("data").GetProperty("lines").GetArrayLength().Should().Be(1);

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_transfer_cannot_move_more_than_the_source_holds_and_nothing_moves()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 2);

        var response = await _desk.TransferAsync(north, south, new Line(product, 3));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ErrorCodeAsync()).Should().Be("INSUFFICIENT_STOCK");
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("lines[0].quantity");
        (await _desk.LevelAsync(product, north)).OnHand.Should().Be(2);
        (await _desk.LevelAsync(product, south)).OnHand.Should().Be(0);

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_transfer_is_all_or_nothing_across_its_lines()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var plenty = await _desk.NewProductAsync();
        var scarce = await _desk.NewProductAsync();
        await _desk.StockAsync(plenty, north, 10);
        await _desk.StockAsync(scarce, north, 1);

        var response = await _desk.TransferAsync(north, south, new Line(plenty, 4), new Line(scarce, 2));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("lines[1].quantity");
        (await _desk.LevelAsync(plenty, north)).OnHand.Should().Be(10);
        (await _desk.LevelAsync(plenty, south)).OnHand.Should().Be(0);                        // the first line was rolled back too

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task The_two_warehouses_must_differ_and_exist_and_be_open()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 5);

        var same = await _desk.TransferAsync(north, north, new Line(product, 1));
        same.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(same)).Should().Contain("toWarehouseId");

        var unknown = await _desk.TransferAsync(north, Guid.NewGuid(), new Line(product, 1));
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(unknown)).Should().Contain("toWarehouseId");

        (await Http.PostAsync($"/api/v1/warehouses/{south}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var closed = await _desk.TransferAsync(north, south, new Line(product, 1));
        closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await closed.ErrorCodeAsync()).Should().Be("WAREHOUSE_INACTIVE");
        (await StockDesk.ErrorFieldsAsync(closed)).Should().Contain("toWarehouseId");

        (await _desk.LevelAsync(product, north)).OnHand.Should().Be(5);
    }

    [Fact]
    public async Task A_transfer_needs_lines_and_positive_quantities()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();

        (await _desk.TransferAsync(north, south)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var negative = await _desk.TransferAsync(north, south, new Line(product, -1));
        negative.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(negative)).Should().Contain("lines[0].quantity");
    }

    [Fact]
    public async Task A_transfer_is_audited_once()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 5);
        var response = await _desk.TransferAsync(north, south, new Line(product, 2));
        var id = (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();

        using var admin = await factory.LoginAdminAsync();
        var body = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/audit-logs?entityType=StockTransfer&entityId={id}&pageSize=100");
        var row = body.GetProperty("data").EnumerateArray().Should().ContainSingle().Subject;

        row.GetProperty("action").GetString().Should().Be("Stock.Transferred");
        row.GetProperty("userId").GetGuid().Should().Be(_desk.UserId);
        row.GetProperty("newValues").GetProperty("FromWarehouseId").GetGuid().Should().Be(north);
    }

    [Fact]
    public async Task An_unknown_transfer_is_a_404()
    {
        (await Http.GetAsync($"/api/v1/inventory/transfers/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_warehouse_with_stock_cannot_be_closed_until_it_is_emptied()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 2);

        var blocked = await Http.PostAsync($"/api/v1/warehouses/{north}/deactivate", null);
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blocked.ErrorCodeAsync()).Should().Be("WAREHOUSE_HAS_STOCK");

        (await _desk.TransferAsync(north, south, new Line(product, 2))).StatusCode.Should().Be(HttpStatusCode.Created);

        var closed = await Http.PostAsync($"/api/v1/warehouses/{north}/deactivate", null);
        closed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await closed.ReadJsonAsync()).GetProperty("data").GetProperty("isActive").GetBoolean().Should().BeFalse();

        (await Http.PostAsync($"/api/v1/warehouses/{Guid.NewGuid()}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Opening_and_closing_a_warehouse_is_audited_with_the_code_as_plain_text()
    {
        var created = await Http.PostAsJsonAsync("/api/v1/warehouses", new { code = StockDesk.Unique("a", 8), name = "Audited" });
        created.EnsureSuccessStatusCode();
        var id = (await created.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
        (await Http.PostAsync($"/api/v1/warehouses/{id}/deactivate", null)).EnsureSuccessStatusCode();

        using var admin = await factory.LoginAdminAsync();
        var body = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/audit-logs?entityType=Warehouse&entityId={id}&pageSize=100");
        var rows = body.GetProperty("data").EnumerateArray().ToList();

        rows.Select(r => r.GetProperty("action").GetString()).Should().BeEquivalentTo("Warehouse.Created", "Warehouse.Deactivated");
        rows.Single(r => r.GetProperty("action").GetString() == "Warehouse.Created")
            .GetProperty("newValues").GetProperty("Code").GetString().Should().NotBeNullOrEmpty();      // "A1B2C3D4", not {"Value":"A1B2C3D4"}
        var closed = rows.Single(r => r.GetProperty("action").GetString() == "Warehouse.Deactivated");
        closed.GetProperty("oldValues").GetProperty("IsActive").GetBoolean().Should().BeTrue();
        closed.GetProperty("newValues").GetProperty("IsActive").GetBoolean().Should().BeFalse();
    }
}
