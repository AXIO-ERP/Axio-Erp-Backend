using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Nexora.Domain.Identity;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// The PRD role matrix applied to the Week 3 endpoints. Reads: who may look. Writes: only a Manager holding the Warehouse
/// scope may change the catalogue or the stock. Forbidden callers must get the 403 envelope BEFORE anything is looked up,
/// so the status never leaks whether an id exists (a forbidden GET on a random id is 403, not 404).
/// </summary>
[Collection("api")]
public sealed class InventoryPermissionTests(NexoraApiFactory factory)
{
    // Who may READ what: role, Manager scope, url, expected status.
    [Theory]
    [InlineData(RoleNames.Admin,      "",                   "/api/v1/products",             HttpStatusCode.Forbidden)]   // Admin administers the system, not the stock
    [InlineData(RoleNames.Admin,      "",                   "/api/v1/inventory/stock",      HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Employee,   "",                   "/api/v1/products",             HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Finance,    "",                   "/api/v1/products",             HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Hr,         "",                   "/api/v1/products",             HttpStatusCode.Forbidden)]   // HR manages people, not stock
    [InlineData(RoleNames.Ceo,        "",                   "/api/v1/products",             HttpStatusCode.OK)]
    [InlineData(RoleNames.Ceo,        "",                   "/api/v1/inventory/stock",      HttpStatusCode.OK)]
    [InlineData(RoleNames.Ceo,        "",                   "/api/v1/inventory/movements",  HttpStatusCode.Forbidden)]   // the CEO reads reports, not the ledger
    [InlineData(RoleNames.Sales,      "",                   "/api/v1/products",             HttpStatusCode.OK)]
    [InlineData(RoleNames.Sales,      "",                   "/api/v1/inventory/stock",      HttpStatusCode.OK)]
    [InlineData(RoleNames.Sales,      "",                   "/api/v1/categories",           HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Sales,      "",                   "/api/v1/inventory/movements",  HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Purchasing, "",                   "/api/v1/products",             HttpStatusCode.OK)]
    [InlineData(RoleNames.Purchasing, "",                   "/api/v1/inventory/stock/low",  HttpStatusCode.OK)]
    [InlineData(RoleNames.Purchasing, "",                   "/api/v1/inventory/movements",  HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Warehouse,  "",                   "/api/v1/products",             HttpStatusCode.OK)]
    [InlineData(RoleNames.Warehouse,  "",                   "/api/v1/categories",           HttpStatusCode.OK)]
    [InlineData(RoleNames.Warehouse,  "",                   "/api/v1/inventory/stock",      HttpStatusCode.OK)]
    [InlineData(RoleNames.Warehouse,  "",                   "/api/v1/inventory/movements",  HttpStatusCode.OK)]
    [InlineData(RoleNames.Manager,    "",                   "/api/v1/products",             HttpStatusCode.Forbidden)]   // a Manager without a scope manages nothing
    [InlineData(RoleNames.Manager,    ScopeCodes.Finance,   "/api/v1/products",             HttpStatusCode.Forbidden)]   // wrong department
    [InlineData(RoleNames.Manager,    ScopeCodes.Sales,     "/api/v1/products",             HttpStatusCode.OK)]          // Sales scope reads the catalogue ...
    [InlineData(RoleNames.Manager,    ScopeCodes.Sales,     "/api/v1/inventory/movements",  HttpStatusCode.Forbidden)]   // ... but not the ledger
    [InlineData(RoleNames.Manager,    ScopeCodes.Warehouse, "/api/v1/inventory/movements",  HttpStatusCode.OK)]
    [InlineData(RoleNames.Manager,    ScopeCodes.Warehouse, "/api/v1/categories",           HttpStatusCode.OK)]
    public async Task Read_matrix(string role, string scope, string url, HttpStatusCode expected)
    {
        using var session = await factory.SignedInAsync(role, scope.Length == 0 ? Array.Empty<string>() : new[] { scope });

        var response = await session.Client.GetAsync(url);

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.Forbidden)
            (await response.ErrorCodeAsync()).Should().Be("FORBIDDEN");
    }

    [Fact]
    public async Task Everyone_who_may_not_write_gets_a_403_on_every_write_endpoint()
    {
        using var desk = await StockDesk.OpenAsync(factory);
        var warehouse = await desk.NewWarehouseAsync();
        var product = await desk.NewProductAsync();
        var category = await desk.NewCategoryAsync();

        var writes = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Post,   "/api/v1/categories", new { name = "x" }),
            (HttpMethod.Put,    $"/api/v1/categories/{category}", new { name = "y" }),
            (HttpMethod.Delete, $"/api/v1/categories/{category}", null),
            (HttpMethod.Post,   "/api/v1/products", new { sku = "NOPE-1", name = "x", categoryId = category, unitPrice = 1, unitCost = 1, minStockLevel = 0 }),
            (HttpMethod.Put,    $"/api/v1/products/{product}", new { name = "x", categoryId = category, unitPrice = 1, unitCost = 1, minStockLevel = 0 }),
            (HttpMethod.Post,   $"/api/v1/products/{product}/deactivate", null),
            (HttpMethod.Post,   $"/api/v1/products/{product}/activate", null),
            (HttpMethod.Delete, $"/api/v1/products/{product}", null),
            (HttpMethod.Post,   $"/api/v1/products/{product}/batches", new { batchNumber = "LOT-1" }),
            (HttpMethod.Post,   $"/api/v1/products/{product}/serials", new { serialValues = new[] { "SN-1" } }),
            (HttpMethod.Post,   "/api/v1/inventory/adjustments", new { warehouseId = warehouse, reasonCode = "X", lines = new[] { new { productId = product, quantityChange = 1 } } }),
            (HttpMethod.Post,   "/api/v1/inventory/transfers", new { fromWarehouseId = warehouse, toWarehouseId = Guid.NewGuid(), lines = new[] { new { productId = product, quantity = 1 } } }),
            (HttpMethod.Post,   $"/api/v1/warehouses/{warehouse}/deactivate", null)
        };

        // The storekeeper READS the whole module and writes none of it (PRD matrix); a Sales manager has no stock-writing permission either.
        foreach (var (role, scope) in new[] { (RoleNames.Warehouse, ""), (RoleNames.Sales, ""), (RoleNames.Manager, ScopeCodes.Sales), (RoleNames.Admin, "") })
        {
            using var session = await factory.SignedInAsync(role, scope.Length == 0 ? Array.Empty<string>() : new[] { scope });
            foreach (var (method, url, body) in writes)
            {
                var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
                var response = await session.Client.SendAsync(request);
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{role}/{scope} must not {method} {url}");
            }
        }

        // And nothing happened: the product is still there, still active, and the category survived.
        (await desk.Http.GetAsync($"/api/v1/products/{product}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await desk.Http.GetAsync($"/api/v1/categories/{category}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_forbidden_caller_cannot_probe_for_ids()
    {
        using var employee = await factory.SignedInAsync(RoleNames.Employee);

        (await employee.Client.GetAsync($"/api/v1/products/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await employee.Client.GetAsync($"/api/v1/inventory/transfers/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await employee.Client.GetAsync("/api/v1/products/by-barcode/123")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Without_a_token_every_Week_3_endpoint_is_a_401()
    {
        var anonymous = factory.NewClient();
        var id = Guid.NewGuid();

        foreach (var url in new[]
                 {
                     "/api/v1/products", $"/api/v1/products/{id}", "/api/v1/products/by-barcode/123", $"/api/v1/products/{id}/batches", $"/api/v1/products/{id}/serials",
                     "/api/v1/categories", "/api/v1/inventory/stock", "/api/v1/inventory/stock/low", "/api/v1/inventory/movements",
                     $"/api/v1/inventory/adjustments/{id}", $"/api/v1/inventory/transfers/{id}"
                 })
            (await anonymous.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, url);

        (await anonymous.PostAsJsonAsync("/api/v1/inventory/adjustments", new { })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync("/api/v1/inventory/transfers", new { })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync($"/api/v1/warehouses/{id}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_manager_without_the_warehouse_scope_gets_the_permission_only_after_the_scope_is_granted()
    {
        // Scope changes take effect on the next request (Week 2 cache invalidation), including for the new endpoints.
        var user = await factory.CreateUserAsync(RoleNames.Manager);
        using var session = await factory.LoginAsync(user.Email, user.Password);
        (await session.Client.GetAsync("/api/v1/inventory/stock")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var admin = await factory.LoginAdminAsync();
        var grant = await admin.Client.PutAsJsonAsync($"/api/v1/users/{user.Id}/scopes", new { scopes = new[] { ScopeCodes.Warehouse } });
        grant.StatusCode.Should().Be(HttpStatusCode.OK);

        (await session.Client.GetAsync("/api/v1/inventory/stock")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
