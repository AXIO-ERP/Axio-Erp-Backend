using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

/// <summary>Products that track batches (food, medicine) or serial numbers (phones, laptops): design 7 and 27.</summary>
[Collection("api")]
public sealed class TrackedStockTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;
    private HttpClient Http => _desk.Http;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    // ── Batches ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_batch_is_created_upper_case_and_its_number_is_unique_per_product()
    {
        var milk = await _desk.NewProductAsync(batches: true);
        var number = StockDesk.Unique("lot-", 6);

        var created = await Http.PostAsJsonAsync($"/api/v1/products/{milk}/batches", new { batchNumber = number, expirationDate = "2030-01-31" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var batch = (await created.ReadJsonAsync()).GetProperty("data");
        batch.GetProperty("batchNumber").GetString().Should().Be(number.ToUpperInvariant());
        batch.GetProperty("expirationDate").GetString().Should().Be("2030-01-31");

        var duplicate = await Http.PostAsJsonAsync($"/api/v1/products/{milk}/batches", new { batchNumber = number.ToUpperInvariant() });
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.ErrorCodeAsync()).Should().Be("BATCH_NUMBER_EXISTS");

        // The same number on ANOTHER product is fine: uniqueness is per product (schema v2).
        var cheese = await _desk.NewProductAsync(batches: true);
        (await Http.PostAsJsonAsync($"/api/v1/products/{cheese}/batches", new { batchNumber = number })).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_product_that_does_not_track_batches_cannot_have_one()
    {
        var plain = await _desk.NewProductAsync();

        var response = await Http.PostAsJsonAsync($"/api/v1/products/{plain}/batches", new { batchNumber = "LOT-1" });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("PRODUCT_NOT_BATCH_TRACKED");
    }

    [Fact]
    public async Task An_expiry_date_before_the_received_date_is_refused()
    {
        var milk = await _desk.NewProductAsync(batches: true);

        var response = await Http.PostAsJsonAsync($"/api/v1/products/{milk}/batches",
            new { batchNumber = StockDesk.Unique("OLD-", 6), receivedDate = "2030-06-01", expirationDate = "2030-05-31" });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("BATCH_EXPIRY_BEFORE_RECEIPT");
    }

    [Fact]
    public async Task Stock_of_a_batch_tracked_product_must_name_its_batch_and_it_must_be_that_products_batch()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var milk = await _desk.NewProductAsync(batches: true);
        var cheese = await _desk.NewProductAsync(batches: true);
        var milkLot = await _desk.NewBatchAsync(milk);
        var cheeseLot = await _desk.NewBatchAsync(cheese);

        var missing = await _desk.AdjustAsync(warehouse, "TEST_SETUP", new Line(milk, 5));
        missing.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await missing.ErrorCodeAsync()).Should().Be("BATCH_REQUIRED");

        var foreign = await _desk.AdjustAsync(warehouse, "TEST_SETUP", new Line(milk, 5, BatchId: cheeseLot));
        foreign.StatusCode.Should().Be(HttpStatusCode.BadRequest);                       // a batch id in the body that is not this product's
        (await StockDesk.ErrorFieldsAsync(foreign)).Should().Contain("lines[0]");

        await _desk.StockAsync(milk, warehouse, 5, batchId: milkLot);
        (await _desk.LevelAsync(milk, warehouse)).OnHand.Should().Be(5);
    }

    [Fact]
    public async Task You_cannot_take_more_from_a_batch_than_it_holds_even_when_the_warehouse_has_enough()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var milk = await _desk.NewProductAsync(batches: true);
        var lotA = await _desk.NewBatchAsync(milk);
        var lotB = await _desk.NewBatchAsync(milk);
        await _desk.StockAsync(milk, warehouse, 10, batchId: lotA);
        await _desk.StockAsync(milk, warehouse, 5, batchId: lotB);                       // 15 on the shelf in total

        var tooMuch = await _desk.AdjustAsync(warehouse, "SPOILED", new Line(milk, -12, BatchId: lotA));

        tooMuch.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await tooMuch.ErrorCodeAsync()).Should().Be("BATCH_QUANTITY_INSUFFICIENT");
        (await _desk.LevelAsync(milk, warehouse)).OnHand.Should().Be(15);                // nothing moved

        await _desk.StockAsync(milk, warehouse, -10, batchId: lotA);                     // all of lot A: fine
        (await _desk.LevelAsync(milk, warehouse)).OnHand.Should().Be(5);
    }

    [Fact]
    public async Task The_ledger_remembers_which_batch_each_movement_touched()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var milk = await _desk.NewProductAsync(batches: true);
        var lot = await _desk.NewBatchAsync(milk);
        await _desk.StockAsync(milk, warehouse, 8, batchId: lot);

        var movements = await _desk.MovementsAsync(milk, warehouse);

        movements.Should().ContainSingle().Which.GetProperty("batchId").GetGuid().Should().Be(lot);
    }

    // ── Serial numbers ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Serial_numbers_are_registered_in_bulk_upper_case_and_in_stock()
    {
        var phone = await _desk.NewProductAsync(serials: true);
        var a = StockDesk.Unique("imei", 8);
        var b = StockDesk.Unique("imei", 8);

        var ids = await _desk.NewSerialsAsync(phone, a, b);

        ids.Should().HaveCount(2);
        var listed = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/products/{phone}/serials?pageSize=50");
        var rows = listed.GetProperty("data").EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("serialValue").GetString()).Should().BeEquivalentTo(a.ToUpperInvariant(), b.ToUpperInvariant());
        rows.Select(r => r.GetProperty("status").GetString()).Should().OnlyContain(s => s == "InStock");
    }

    [Fact]
    public async Task A_serial_repeated_in_one_request_is_a_400_and_one_already_registered_is_a_409()
    {
        var phone = await _desk.NewProductAsync(serials: true);
        var taken = StockDesk.Unique("SN", 8);
        await _desk.NewSerialsAsync(phone, taken);

        var repeated = await Http.PostAsJsonAsync($"/api/v1/products/{phone}/serials", new { serialValues = new[] { "A-1", "a-1" } });
        repeated.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(repeated)).Should().Contain("serialValues[1]");

        var again = await Http.PostAsJsonAsync($"/api/v1/products/{phone}/serials", new { serialValues = new[] { StockDesk.Unique("NEW", 8), taken.ToLowerInvariant() } });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.ErrorCodeAsync()).Should().Be("SERIAL_NUMBER_EXISTS");
    }

    [Fact]
    public async Task A_serial_arrives_once_and_moves_one_unit_at_a_time()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var phone = await _desk.NewProductAsync(serials: true);
        var serial = (await _desk.NewSerialsAsync(phone, StockDesk.Unique("SN", 8))).Single();

        var noSerial = await _desk.AdjustAsync(warehouse, "TEST_SETUP", new Line(phone, 1));
        noSerial.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await noSerial.ErrorCodeAsync()).Should().Be("SERIAL_REQUIRED");

        var two = await _desk.AdjustAsync(warehouse, "TEST_SETUP", new Line(phone, 2, SerialId: serial));
        two.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await two.ErrorCodeAsync()).Should().Be("SERIAL_QUANTITY_INVALID");

        await _desk.StockAsync(phone, warehouse, 1, serialId: serial);

        var twice = await _desk.AdjustAsync(warehouse, "TEST_SETUP", new Line(phone, 1, SerialId: serial));
        twice.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await twice.ErrorCodeAsync()).Should().Be("SERIAL_ALREADY_IN_STOCK");

        (await _desk.LevelAsync(phone, warehouse)).OnHand.Should().Be(1);
    }

    [Fact]
    public async Task A_serial_can_only_leave_the_warehouse_it_is_in_and_a_transfer_moves_it()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var phone = await _desk.NewProductAsync(serials: true);
        var serial = (await _desk.NewSerialsAsync(phone, StockDesk.Unique("SN", 8))).Single();
        await _desk.StockAsync(phone, north, 1, serialId: serial);

        var transfer = await _desk.TransferAsync(north, south, new Line(phone, 1, SerialId: serial));
        transfer.StatusCode.Should().Be(HttpStatusCode.Created);

        var wrongPlace = await _desk.AdjustAsync(north, "LOST", new Line(phone, -1, SerialId: serial));
        wrongPlace.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await wrongPlace.ErrorCodeAsync()).Should().Be("SERIAL_NOT_IN_WAREHOUSE");

        await _desk.StockAsync(phone, south, -1, serialId: serial);                      // it IS in the south warehouse
        (await _desk.LevelAsync(phone, south)).OnHand.Should().Be(0);
        (await _desk.LevelAsync(phone, north)).OnHand.Should().Be(0);
    }

    [Fact]
    public async Task Serials_can_be_filtered_by_status_and_searched()
    {
        var phone = await _desk.NewProductAsync(serials: true);
        var token = StockDesk.Unique("find", 6).ToUpperInvariant();
        await _desk.NewSerialsAsync(phone, $"{token}-1", $"{token}-2", StockDesk.Unique("other", 6));

        var found = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/products/{phone}/serials?search={token}&status=InStock");
        found.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(2);

        var sold = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/products/{phone}/serials?status=Sold");
        sold.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(0);
    }
}
