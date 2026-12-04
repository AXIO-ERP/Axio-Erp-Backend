using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Nexora.Domain.Identity;

namespace Nexora.Api.IntegrationTests;

/// <summary>One line of an adjustment (Quantity is signed) or of a transfer (Quantity is positive).</summary>
public readonly record struct Line(Guid ProductId, int Quantity, Guid? BatchId = null, Guid? SerialId = null);

public readonly record struct StockLevel(int OnHand, int Reserved, int Sellable);

/// <summary>
/// A stock manager's desk for the tests: a signed-in Manager with the Warehouse scope (the combination that holds all twelve inventory
/// permissions, Week 2's role catalogue) plus short helpers that create products, warehouses and stock through the REAL endpoints. Every helper that expects success
/// asserts it and prints the response body when it fails, so a broken setup says why instead of "Expected 201 but found 400".
/// </summary>
public sealed class StockDesk : IDisposable
{
    private readonly Session _session;
    private int? _category;

    private StockDesk(Session session) => _session = session;

    public static async Task<StockDesk> OpenAsync(NexoraApiFactory factory) =>
        new(await factory.SignedInAsync(RoleNames.Manager, ScopeCodes.Warehouse));

    public HttpClient Http => _session.Client;
    public Guid UserId => _session.UserId;
    public void Dispose() => _session.Dispose();

    public static string Unique(string prefix, int length = 10) => prefix + Guid.NewGuid().ToString("N")[..length];

    // ── Creating things ──────────────────────────────────────────────────────────────────────

    public async Task<int> NewCategoryAsync(string? name = null, int? parentId = null)
    {
        var response = await Http.PostAsJsonAsync("/api/v1/categories", new { name = name ?? Unique("Cat-"), parentCategoryId = parentId });
        await Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetInt32();
    }

    /// <summary>All products of a test share one category unless the test asks for its own.</summary>
    public async Task<int> DefaultCategoryAsync() => _category ??= await NewCategoryAsync();

    public Task<HttpResponseMessage> PostProductAsync(object body) => Http.PostAsJsonAsync("/api/v1/products", body);

    public async Task<Guid> NewProductAsync(
        string? sku = null, string? name = null, int? categoryId = null, string? barcode = null,
        decimal price = 25m, decimal cost = 15m, int min = 0, bool batches = false, bool serials = false)
    {
        var response = await PostProductAsync(new
        {
            sku = sku ?? Unique("SKU-"),
            name = name ?? Unique("Product "),
            categoryId = categoryId ?? await DefaultCategoryAsync(),
            barcode,
            unitPrice = price,
            unitCost = cost,
            minStockLevel = min,
            tracksBatches = batches,
            tracksSerials = serials
        });
        await Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
    }

    public async Task<Guid> NewWarehouseAsync()
    {
        var response = await Http.PostAsJsonAsync("/api/v1/warehouses", new { code = Unique("W", 9), name = "Test warehouse" });
        await Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
    }

    public async Task<Guid> NewBatchAsync(Guid productId, string? number = null)
    {
        var response = await Http.PostAsJsonAsync($"/api/v1/products/{productId}/batches", new { batchNumber = number ?? Unique("LOT-", 6) });
        await Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
    }

    /// <summary>Registers the serial numbers and returns their ids in the order given.</summary>
    public async Task<List<Guid>> NewSerialsAsync(Guid productId, params string[] values)
    {
        var response = await Http.PostAsJsonAsync($"/api/v1/products/{productId}/serials", new { serialValues = values });
        await Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
    }

    // ── Moving stock ─────────────────────────────────────────────────────────────────────────

    public Task<HttpResponseMessage> AdjustAsync(Guid warehouseId, string reasonCode, params Line[] lines) =>
        Http.PostAsJsonAsync("/api/v1/inventory/adjustments", new
        {
            warehouseId,
            reasonCode,
            lines = lines.Select(l => new { productId = l.ProductId, quantityChange = l.Quantity, batchId = l.BatchId, serialNumberId = l.SerialId })
        });

    /// <summary>Stock arrives (or leaves, with a negative quantity). Asserts success. Returns the adjustment id.</summary>
    public async Task<Guid> StockAsync(Guid productId, Guid warehouseId, int quantity, Guid? batchId = null, Guid? serialId = null)
    {
        var response = await AdjustAsync(warehouseId, "TEST_SETUP", new Line(productId, quantity, batchId, serialId));
        await Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
    }

    public Task<HttpResponseMessage> TransferAsync(Guid from, Guid to, params Line[] lines) =>
        Http.PostAsJsonAsync("/api/v1/inventory/transfers", new
        {
            fromWarehouseId = from,
            toWarehouseId = to,
            lines = lines.Select(l => new { productId = l.ProductId, quantity = l.Quantity, batchId = l.BatchId, serialNumberId = l.SerialId })
        });

    // ── Looking at stock ─────────────────────────────────────────────────────────────────────

    public async Task<StockLevel> LevelAsync(Guid productId, Guid warehouseId)
    {
        var body = await Http.GetFromJsonAsync<JsonElement>($"/api/v1/inventory/stock?productId={productId}&warehouseId={warehouseId}");
        var rows = body.GetProperty("data").EnumerateArray().ToList();
        if (rows.Count == 0) return new StockLevel(0, 0, 0);          // a StockItem is created lazily: no row means nothing was ever here

        var row = rows.Single();
        return new StockLevel(row.GetProperty("quantityOnHand").GetInt32(), row.GetProperty("quantityReserved").GetInt32(), row.GetProperty("quantitySellable").GetInt32());
    }

    /// <summary>Oldest first.</summary>
    public async Task<List<JsonElement>> MovementsAsync(Guid productId, Guid? warehouseId = null)
    {
        var url = $"/api/v1/inventory/movements?productId={productId}&pageSize=100&sort=occurredAt" + (warehouseId is null ? "" : $"&warehouseId={warehouseId}");
        return (await Http.GetFromJsonAsync<JsonElement>(url)).GetProperty("data").EnumerateArray().ToList();
    }

    // ── Assertions that explain themselves ───────────────────────────────────────────────────

    public static async Task Succeeded(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, $"the response body was: {body}");
    }

    public static async Task<List<string?>> ErrorFieldsAsync(HttpResponseMessage response)
    {
        var error = (await response.ReadJsonAsync()).GetProperty("error");
        return error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array
            ? details.EnumerateArray().Select(d => d.GetProperty("field").GetString()).ToList()
            : [];
    }
}