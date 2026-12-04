using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

/// <summary>Design 7: adjustments, levels, the append-only ledger and low-stock. Every test finishes by proving the ledger still adds up.</summary>
[Collection("api")]
public sealed class StockEndpointsTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;
    private HttpClient Http => _desk.Http;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    // ── Adjustments ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Stock_in_creates_the_stock_row_lazily_and_one_ledger_row_that_names_its_document()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        (await _desk.LevelAsync(product, warehouse)).Should().Be(new StockLevel(0, 0, 0));       // no row yet

        var response = await _desk.AdjustAsync(warehouse, "OPENING_BALANCE", new Line(product, 12));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        var adjustmentId = (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();

        (await _desk.LevelAsync(product, warehouse)).Should().Be(new StockLevel(12, 0, 12));
        var movement = (await _desk.MovementsAsync(product, warehouse)).Should().ContainSingle().Subject;
        movement.GetProperty("movementType").GetString().Should().Be("Adjustment");
        movement.GetProperty("quantity").GetInt32().Should().Be(12);
        movement.GetProperty("referenceType").GetString().Should().Be("StockAdjustment");
        movement.GetProperty("referenceId").GetGuid().Should().Be(adjustmentId);

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Stock_out_reduces_the_balance_and_the_adjustment_can_be_read_back()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 10);

        var response = await _desk.AdjustAsync(warehouse, "damaged in transit", new Line(product, -3));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var data = (await response.ReadJsonAsync()).GetProperty("data");
        data.GetProperty("reasonCode").GetString().Should().Be("DAMAGED_IN_TRANSIT");           // spaces become underscores, upper case

        (await _desk.LevelAsync(product, warehouse)).OnHand.Should().Be(7);

        var read = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/adjustments/{data.GetProperty("id").GetGuid()}");
        var line = read.GetProperty("data").GetProperty("lines").EnumerateArray().Should().ContainSingle().Subject;
        line.GetProperty("productId").GetGuid().Should().Be(product);
        line.GetProperty("quantityChange").GetInt32().Should().Be(-3);
        read.GetProperty("data").GetProperty("adjustedByUserId").GetGuid().Should().Be(_desk.UserId);

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Taking_more_than_is_there_is_a_409_that_names_the_line_and_changes_nothing()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 5);

        var response = await _desk.AdjustAsync(warehouse, "LOST", new Line(product, -6));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ErrorCodeAsync()).Should().Be("INSUFFICIENT_STOCK");
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("lines[0].quantityChange");
        (await _desk.LevelAsync(product, warehouse)).OnHand.Should().Be(5);
        (await _desk.MovementsAsync(product, warehouse)).Should().HaveCount(1);                  // only the original stock-in

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_document_is_all_or_nothing_when_its_second_line_fails_the_first_is_not_applied()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var plenty = await _desk.NewProductAsync();
        var scarce = await _desk.NewProductAsync();
        await _desk.StockAsync(plenty, warehouse, 20);
        await _desk.StockAsync(scarce, warehouse, 1);

        var response = await _desk.AdjustAsync(warehouse, "LOST", new Line(plenty, -5), new Line(scarce, -2));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("lines[1].quantityChange");   // the SECOND line is named
        (await _desk.LevelAsync(plenty, warehouse)).OnHand.Should().Be(20);                          // the first line was NOT applied
        (await _desk.LevelAsync(scarce, warehouse)).OnHand.Should().Be(1);

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Bad_documents_are_refused_before_any_stock_moves()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();

        var noReason = await _desk.AdjustAsync(warehouse, "", new Line(product, 1));
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(noReason)).Should().Contain("reasonCode");

        var badReason = await _desk.AdjustAsync(warehouse, "no/slashes!", new Line(product, 1));
        badReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var zeroLine = await _desk.AdjustAsync(warehouse, "COUNT", new Line(product, 0));
        zeroLine.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(zeroLine)).Should().Contain("lines[0].quantityChange");

        var noLines = await _desk.AdjustAsync(warehouse, "COUNT");
        noLines.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var twice = await _desk.AdjustAsync(warehouse, "COUNT", new Line(product, 1), new Line(product, 2));
        twice.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);                           // same product twice on one document
        (await twice.ErrorCodeAsync()).Should().Be("ADJUSTMENT_DUPLICATE_LINE");

        (await _desk.LevelAsync(product, warehouse)).OnHand.Should().Be(0);
    }

    [Fact]
    public async Task Things_named_in_the_body_that_do_not_exist_are_a_400_and_a_closed_warehouse_is_a_409()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();

        var noWarehouse = await _desk.AdjustAsync(Guid.NewGuid(), "COUNT", new Line(product, 1));
        noWarehouse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(noWarehouse)).Should().Contain("warehouseId");

        var noProduct = await _desk.AdjustAsync(warehouse, "COUNT", new Line(Guid.NewGuid(), 1));
        noProduct.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(noProduct)).Should().Contain("lines[0]");

        (await Http.PostAsync($"/api/v1/warehouses/{warehouse}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var closed = await _desk.AdjustAsync(warehouse, "COUNT", new Line(product, 1));
        closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await closed.ErrorCodeAsync()).Should().Be("WAREHOUSE_INACTIVE");
    }

    [Fact]
    public async Task An_unknown_adjustment_is_a_404()
    {
        (await Http.GetAsync($"/api/v1/inventory/adjustments/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_adjustment_is_audited_once_with_its_lines_and_the_user_who_made_it()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        var id = await _desk.StockAsync(product, warehouse, 9);

        using var admin = await factory.LoginAdminAsync();
        var body = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/audit-logs?entityType=StockAdjustment&entityId={id}&pageSize=100");
        var row = body.GetProperty("data").EnumerateArray().Should().ContainSingle().Subject;

        row.GetProperty("action").GetString().Should().Be("Stock.Adjusted");
        row.GetProperty("userId").GetGuid().Should().Be(_desk.UserId);
        var lines = row.GetProperty("newValues").GetProperty("Lines").EnumerateArray().ToList();
        lines.Should().ContainSingle().Which.GetProperty("QuantityChange").GetInt32().Should().Be(9);
        row.GetProperty("newValues").GetProperty("ReasonCode").GetString().Should().Be("TEST_SETUP");
    }

    [Fact]
    public async Task A_refused_adjustment_leaves_no_audit_row()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        using var admin = await factory.LoginAdminAsync();
        var before = await AuditCountAsync(admin, "StockAdjustment");

        (await _desk.AdjustAsync(warehouse, "LOST", new Line(product, -1))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await AuditCountAsync(admin, "StockAdjustment")).Should().Be(before);
    }

    // ── Levels ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Levels_can_be_filtered_by_product_and_warehouse_and_sorted_and_show_sellable()
    {
        var north = await _desk.NewWarehouseAsync();
        var south = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, north, 3);
        await _desk.StockAsync(product, south, 8);

        var both = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/stock?productId={product}&sort=-onHand");
        var rows = both.GetProperty("data").EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("quantityOnHand").GetInt32()).Should().Equal(8, 3);
        rows.Should().OnlyContain(r => r.GetProperty("quantitySellable").GetInt32() == r.GetProperty("quantityOnHand").GetInt32() - r.GetProperty("quantityReserved").GetInt32());
        rows[0].GetProperty("warehouseCode").GetString().Should().NotBeNullOrEmpty();
        rows[0].GetProperty("sku").GetString().Should().NotBeNullOrEmpty();

        var onlyNorth = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/stock?productId={product}&warehouseId={north}");
        onlyNorth.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(1);

        (await Http.GetAsync("/api/v1/inventory/stock?sort=quantity;drop")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── Low stock ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Low_stock_lists_active_products_at_or_below_their_minimum_and_counts_no_stock_as_zero()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var low = await _desk.NewProductAsync(min: 10);
        var exactlyAtMinimum = await _desk.NewProductAsync(min: 10);
        var healthy = await _desk.NewProductAsync(min: 10);
        var neverStocked = await _desk.NewProductAsync(min: 10);
        var noMinimum = await _desk.NewProductAsync(min: 0);
        var discontinued = await _desk.NewProductAsync(min: 10);
        await _desk.StockAsync(low, warehouse, 4);
        await _desk.StockAsync(exactlyAtMinimum, warehouse, 10);
        await _desk.StockAsync(healthy, warehouse, 11);
        await _desk.StockAsync(discontinued, warehouse, 1);
        (await Http.PostAsync($"/api/v1/products/{discontinued}/deactivate", null)).EnsureSuccessStatusCode();

        var listed = (await AllLowStockAsync()).ToDictionary(r => r.GetProperty("productId").GetGuid());

        listed.Should().ContainKey(low);
        listed[low].GetProperty("quantitySellable").GetInt32().Should().Be(4);
        listed.Should().ContainKey(exactlyAtMinimum);                           // "at or below": 10 <= 10
        listed.Should().ContainKey(neverStocked);                               // no StockItem at all = 0 on hand = the most urgent
        listed[neverStocked].GetProperty("quantitySellable").GetInt32().Should().Be(0);
        listed.Should().NotContainKey(healthy);
        listed.Should().NotContainKey(noMinimum);                               // minimum 0 = "never alert"
        listed.Should().NotContainKey(discontinued);                            // inactive products are not reordered
    }

    // ── Ledger ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_movement_history_can_be_filtered_and_is_newest_first_by_default()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        var first = await _desk.StockAsync(product, warehouse, 10);
        var second = await _desk.StockAsync(product, warehouse, -4);

        var newestFirst = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/movements?productId={product}");
        newestFirst.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("referenceId").GetGuid()).Should().Equal(second, first);

        var oldestFirst = await _desk.MovementsAsync(product);
        oldestFirst.Select(m => m.GetProperty("referenceId").GetGuid()).Should().Equal(first, second);

        var byDocument = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/movements?referenceType=StockAdjustment&referenceId={first}");
        byDocument.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(1);

        var byType = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/movements?productId={product}&type=Receipt");
        byType.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(0);             // adjustments are not receipts

        var future = Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("O"));
        var none = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/movements?productId={product}&fromUtc={future}");
        none.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task The_movement_history_refuses_a_backwards_date_range_and_an_unknown_sort()
    {
        var now = DateTime.UtcNow;
        var from = Uri.EscapeDataString(now.ToString("O"));
        var to = Uri.EscapeDataString(now.AddDays(-1).ToString("O"));

        (await Http.GetAsync($"/api/v1/inventory/movements?fromUtc={from}&toUtc={to}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Http.GetAsync("/api/v1/inventory/movements?sort=quantity")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task There_is_no_endpoint_that_edits_or_deletes_a_movement()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var product = await _desk.NewProductAsync();
        await _desk.StockAsync(product, warehouse, 2);
        var id = (await _desk.MovementsAsync(product)).Single().GetProperty("id").GetGuid();

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete, HttpMethod.Post })
        {
            var response = await Http.SendAsync(new HttpRequestMessage(method, $"/api/v1/inventory/movements/{id}") { Content = JsonContent.Create(new { quantity = 99 }) });
            response.StatusCode.Should().BeOneOf(new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        }
    }

    [Fact]
    public async Task The_whole_ledger_adds_up_for_everything_written_so_far_by_the_test_run()
    {
        // The order in which xUnit runs the classes is not defined, so this test audits whatever exists when it runs. The other tests
        // in this class that change stock, and the transfer, reservation and concurrency classes in 3G, end with the same check.
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    private async Task<List<JsonElement>> AllLowStockAsync()
    {
        var all = new List<JsonElement>();
        for (var page = 1; page <= 50; page++)
        {
            var body = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/stock/low?page={page}&pageSize=100");
            all.AddRange(body.GetProperty("data").EnumerateArray());
            if (all.Count >= body.GetProperty("meta").GetProperty("totalCount").GetInt32()) break;
        }
        return all;
    }

    private static async Task<int> AuditCountAsync(Session admin, string entityType) =>
        (await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/audit-logs?entityType={entityType}&pageSize=1")).GetProperty("meta").GetProperty("totalCount").GetInt32();
}