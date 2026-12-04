using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

[Collection("api")]
public sealed class ProductEndpointsTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private StockDesk _desk = null!;
    private HttpClient Http => _desk.Http;

    public async Task InitializeAsync() => _desk = await StockDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    private static string NewBarcode() => "BC" + Guid.NewGuid().ToString("N")[..12];

    [Fact]
    public async Task Create_returns_201_and_the_sku_is_stored_upper_case()
    {
        var sku = StockDesk.Unique("lap-");
        var response = await _desk.PostProductAsync(new
        {
            sku,
            name = "Laptop 14",
            categoryId = await _desk.DefaultCategoryAsync(),
            barcode = (string?)null,
            unitPrice = 899.99m,
            unitCost = 640m,
            minStockLevel = 5,
            tracksBatches = false,
            tracksSerials = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().NotBeNull();
        var product = (await response.ReadJsonAsync()).GetProperty("data");
        product.GetProperty("sku").GetString().Should().Be(sku.ToUpperInvariant());
        product.GetProperty("unitPrice").GetDecimal().Should().Be(899.99m);
        product.GetProperty("currencyCode").GetString().Should().Be("USD");             // one currency (design A-9)
        product.GetProperty("isActive").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_duplicate_sku_is_a_409_whatever_the_case()
    {
        var sku = StockDesk.Unique("dup-");
        await _desk.NewProductAsync(sku: sku);

        var response = await _desk.PostProductAsync(new
        {
            sku = sku.ToUpperInvariant(),
            name = "Second",
            categoryId = await _desk.DefaultCategoryAsync(),
            unitPrice = 1m,
            unitCost = 1m,
            minStockLevel = 0,
            tracksBatches = false,
            tracksSerials = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ErrorCodeAsync()).Should().Be("PRODUCT_SKU_EXISTS");
    }

    [Fact]
    public async Task A_barcode_belongs_to_one_product_but_many_products_may_have_none()
    {
        var barcode = NewBarcode();
        await _desk.NewProductAsync(barcode: barcode);
        await _desk.NewProductAsync();
        await _desk.NewProductAsync();                                  // several products with NO barcode: the unique index ignores NULL

        var clash = await _desk.PostProductAsync(new
        {
            sku = StockDesk.Unique("BC-"),
            name = "Clash",
            categoryId = await _desk.DefaultCategoryAsync(),
            barcode,
            unitPrice = 1m,
            unitCost = 1m,
            minStockLevel = 0,
            tracksBatches = false,
            tracksSerials = false
        });

        clash.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await clash.ErrorCodeAsync()).Should().Be("PRODUCT_BARCODE_EXISTS");
    }

    [Fact]
    public async Task Bad_input_is_a_400_listing_every_bad_field_at_once()
    {
        var response = await _desk.PostProductAsync(new
        {
            sku = "bad sku!",
            name = "",
            categoryId = 0,
            barcode = (string?)null,
            unitPrice = -1m,
            unitCost = -2m,
            minStockLevel = -1,
            tracksBatches = false,
            tracksSerials = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ErrorCodeAsync()).Should().Be("VALIDATION_ERROR");
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain(new[] { "sku", "name", "categoryId", "unitPrice", "unitCost", "minStockLevel" });
    }

    [Fact]
    public async Task A_price_with_more_than_four_decimals_breaks_a_business_rule_so_it_is_a_422()
    {
        var response = await _desk.PostProductAsync(new
        {
            sku = StockDesk.Unique("DEC-"),
            name = "Too precise",
            categoryId = await _desk.DefaultCategoryAsync(),
            unitPrice = 1.23456m,
            unitCost = 1m,
            minStockLevel = 0,
            tracksBatches = false,
            tracksSerials = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("MONEY_PRECISION");
    }

    [Fact]
    public async Task An_unknown_category_is_a_400_that_names_the_field()
    {
        var response = await _desk.PostProductAsync(new
        {
            sku = StockDesk.Unique("NC-"),
            name = "No category",
            categoryId = 999_999,
            unitPrice = 1m,
            unitCost = 1m,
            minStockLevel = 0,
            tracksBatches = false,
            tracksSerials = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StockDesk.ErrorFieldsAsync(response)).Should().Contain("categoryId");
    }

    [Fact]
    public async Task Put_replaces_the_editable_fields_and_leaves_sku_and_tracking_alone()
    {
        var sku = StockDesk.Unique("PUT-");
        var id = await _desk.NewProductAsync(sku: sku, serials: true);
        var barcode = NewBarcode();

        var response = await Http.PutAsJsonAsync($"/api/v1/products/{id}", new
        {
            name = "Renamed",
            categoryId = await _desk.NewCategoryAsync(),
            barcode,
            unitPrice = 30m,
            unitCost = 20m,
            minStockLevel = 7
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var product = (await response.ReadJsonAsync()).GetProperty("data");
        product.GetProperty("name").GetString().Should().Be("Renamed");
        product.GetProperty("barcode").GetString().Should().Be(barcode);
        product.GetProperty("unitPrice").GetDecimal().Should().Be(30m);
        product.GetProperty("minStockLevel").GetInt32().Should().Be(7);
        product.GetProperty("sku").GetString().Should().Be(sku.ToUpperInvariant());      // immutable
        product.GetProperty("tracksSerials").GetBoolean().Should().BeTrue();             // immutable
    }

    [Fact]
    public async Task A_product_may_keep_its_own_barcode_but_not_take_anothers()
    {
        var mine = NewBarcode();
        var other = NewBarcode();
        var id = await _desk.NewProductAsync(barcode: mine);
        await _desk.NewProductAsync(barcode: other);
        var category = await _desk.DefaultCategoryAsync();

        var keep = await Http.PutAsJsonAsync($"/api/v1/products/{id}", new { name = "Same barcode", categoryId = category, barcode = mine, unitPrice = 1m, unitCost = 1m, minStockLevel = 0 });
        keep.StatusCode.Should().Be(HttpStatusCode.OK);

        var steal = await Http.PutAsJsonAsync($"/api/v1/products/{id}", new { name = "Stolen barcode", categoryId = category, barcode = other, unitPrice = 1m, unitCost = 1m, minStockLevel = 0 });
        steal.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await steal.ErrorCodeAsync()).Should().Be("PRODUCT_BARCODE_EXISTS");
    }

    [Fact]
    public async Task List_searches_by_name_filters_by_category_and_sorts_by_price()
    {
        var category = await _desk.NewCategoryAsync();
        var token = StockDesk.Unique("find", 8);
        await _desk.NewProductAsync(name: $"{token} cheap", categoryId: category, price: 5m);
        await _desk.NewProductAsync(name: $"{token} dear", categoryId: category, price: 50m);
        await _desk.NewProductAsync(name: $"{token} mid", categoryId: category, price: 20m);
        await _desk.NewProductAsync(name: $"{token} elsewhere");                      // other category

        var body = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/products?search={token}&categoryId={category}&sort=-price");

        body.GetProperty("data").EnumerateArray().Select(p => p.GetProperty("unitPrice").GetDecimal()).Should().Equal(50m, 20m, 5m);
        body.GetProperty("meta").GetProperty("totalCount").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task Search_also_finds_an_exact_sku_and_an_exact_barcode()
    {
        var sku = StockDesk.Unique("EXACT-");
        var barcode = NewBarcode();
        var id = await _desk.NewProductAsync(sku: sku, barcode: barcode, name: "Nothing like the search words");

        foreach (var term in new[] { sku, sku.ToLowerInvariant(), barcode })
        {
            var body = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/products?search={term}");
            body.GetProperty("data").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().Contain(id, $"searching '{term}'");
        }
    }

    [Fact]
    public async Task An_unknown_sort_is_a_400_so_a_client_can_never_name_a_column()
    {
        (await Http.GetAsync("/api/v1/products?sort=PasswordHash")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_scanner_endpoint_finds_a_product_by_barcode()
    {
        var barcode = NewBarcode();
        var id = await _desk.NewProductAsync(barcode: barcode);

        var found = await Http.GetAsync($"/api/v1/products/by-barcode/{barcode}");
        found.StatusCode.Should().Be(HttpStatusCode.OK);
        (await found.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid().Should().Be(id);

        (await Http.GetAsync($"/api/v1/products/by-barcode/{NewBarcode()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.GetAsync("/api/v1/products/by-barcode/not%20a%20barcode!")).StatusCode.Should().Be(HttpStatusCode.NotFound);   // malformed: nothing can have it
    }

    [Fact]
    public async Task Deactivate_and_activate_toggle_the_flag_and_repeating_either_is_a_422()
    {
        var id = await _desk.NewProductAsync();

        var off = await Http.PostAsync($"/api/v1/products/{id}/deactivate", null);
        off.StatusCode.Should().Be(HttpStatusCode.OK);
        (await off.ReadJsonAsync()).GetProperty("data").GetProperty("isActive").GetBoolean().Should().BeFalse();

        var again = await Http.PostAsync($"/api/v1/products/{id}/deactivate", null);
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await again.ErrorCodeAsync()).Should().Be("PRODUCT_ALREADY_INACTIVE");

        var inactive = await Http.GetFromJsonAsync<JsonElement>("/api/v1/products?isActive=false&pageSize=100");
        inactive.GetProperty("data").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().Contain(id);

        (await Http.PostAsync($"/api/v1/products/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Http.PostAsync($"/api/v1/products/{id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Delete_is_soft_hides_the_product_and_frees_the_sku()
    {
        var sku = StockDesk.Unique("DEL-");
        var id = await _desk.NewProductAsync(sku: sku);

        (await Http.DeleteAsync($"/api/v1/products/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Http.GetAsync($"/api/v1/products/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var reused = await _desk.NewProductAsync(sku: sku);                         // the filtered unique index only counts live rows
        reused.Should().NotBe(id);
    }

    [Fact]
    public async Task A_product_with_stock_cannot_be_deleted_until_the_stock_is_gone()
    {
        var warehouse = await _desk.NewWarehouseAsync();
        var id = await _desk.NewProductAsync();
        await _desk.StockAsync(id, warehouse, 4);

        var blocked = await Http.DeleteAsync($"/api/v1/products/{id}");
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blocked.ErrorCodeAsync()).Should().Be("PRODUCT_HAS_STOCK");

        await _desk.StockAsync(id, warehouse, -4);
        (await Http.DeleteAsync($"/api/v1/products/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Unknown_products_are_404s()
    {
        var id = Guid.NewGuid();
        (await Http.GetAsync($"/api/v1/products/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.PutAsJsonAsync($"/api/v1/products/{id}", new { name = "x", categoryId = 1, unitPrice = 1m, unitCost = 1m, minStockLevel = 0 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.PostAsync($"/api/v1/products/{id}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Http.DeleteAsync($"/api/v1/products/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_price_change_is_audited_with_the_old_and_new_price_as_plain_numbers()
    {
        var id = await _desk.NewProductAsync(price: 25m);
        var response = await Http.PutAsJsonAsync($"/api/v1/products/{id}", new
        {
            name = "Repriced",
            categoryId = await _desk.DefaultCategoryAsync(),
            unitPrice = 31.5m,
            unitCost = 15m,
            minStockLevel = 0
        });
        response.EnsureSuccessStatusCode();

        using var admin = await factory.LoginAdminAsync();
        var body = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/audit-logs?entityType=Product&entityId={id}&pageSize=100");
        var rows = body.GetProperty("data").EnumerateArray().ToList();

        rows.Select(r => r.GetProperty("action").GetString()).Should().Contain(new[] { "Product.Created", "Product.Updated" });
        var update = rows.Single(r => r.GetProperty("action").GetString() == "Product.Updated");
        update.GetProperty("userId").GetGuid().Should().Be(_desk.UserId);
        update.GetProperty("oldValues").GetProperty("UnitPrice").GetDecimal().Should().Be(25m);      // a number, not {"Amount":25}
        update.GetProperty("newValues").GetProperty("UnitPrice").GetDecimal().Should().Be(31.5m);
        update.GetProperty("newValues").TryGetProperty("ModifiedByUserId", out _).Should().BeFalse();   // noise the audit row already carries
    }
}