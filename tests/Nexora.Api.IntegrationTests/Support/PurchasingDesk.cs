using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Domain.Identity;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// The cast of a purchasing story, signed in through the real endpoints: a warehouse clerk who asks for goods, a purchasing clerk who
/// manages suppliers (and may NOT approve), and a Purchasing Manager who approves (design A-7). Plus short helpers for requests and the outbox.
/// </summary>
public sealed class PurchasingDesk : IDisposable
{
    private readonly NexoraApiFactory _factory;
    private readonly StockDesk _stock;

    private PurchasingDesk(NexoraApiFactory factory, StockDesk stock, Session clerk, Session purchasing, Session manager)
    {
        _factory = factory; _stock = stock; Clerk = clerk; Purchasing = purchasing; Manager = manager;
    }

    public Session Clerk { get; }           // Warehouse role: purchasing.pr.create + purchasing.pr.read
    public Session Purchasing { get; }      // Purchasing role: suppliers, requests, but NOT purchasing.pr.approve
    public Session Manager { get; }         // Manager + DepartmentScope "Purchasing": the only one who approves

    public static async Task<PurchasingDesk> OpenAsync(NexoraApiFactory factory) =>
        new(factory,
            await StockDesk.OpenAsync(factory),
            await factory.SignedInAsync(RoleNames.Warehouse),
            await factory.SignedInAsync(RoleNames.Purchasing),
            await factory.SignedInAsync(RoleNames.Manager, ScopeCodes.Purchasing));

    public Task<Guid> NewProductAsync() => _stock.NewProductAsync();
    public Task<HttpResponseMessage> DeactivateProductAsync(Guid productId) => _stock.Http.PostAsync($"/api/v1/products/{productId}/deactivate", null);

    public static object Line(Guid productId, int quantity = 5, decimal cost = 12.5m) => new { productId, quantity, estimatedUnitCost = cost };

    /// <summary>Creates a request through the real endpoint and asserts 201. Returns the "data" object.</summary>
    public async Task<JsonElement> NewRequestAsync(HttpClient as_, Guid productId, bool submitNow = false, int quantity = 5, decimal cost = 12.5m)
    {
        var response = await as_.PostAsJsonAsync("/api/v1/purchase-requests", new { lines = new[] { Line(productId, quantity, cost) }, submitNow });
        await StockDesk.Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data");
    }

    public static Task<HttpResponseMessage> ApproveAsync(HttpClient as_, Guid id) => as_.PostAsync($"/api/v1/purchase-requests/{id}/approve", null);
    public static Task<HttpResponseMessage> SubmitAsync(HttpClient as_, Guid id) => as_.PostAsync($"/api/v1/purchase-requests/{id}/submit", null);

    public static async Task<string> StatusAsync(HttpClient as_, Guid id) =>
        (await as_.GetFromJsonAsync<JsonElement>($"/api/v1/purchase-requests/{id}")).GetProperty("data").GetProperty("status").GetString()!;

    /// <summary>Outbox rows (any state) whose routing key is <paramref name="routingKey"/> and whose payload mentions <paramref name="aggregateId"/>.</summary>
    public Task<List<OutboxMessage>> OutboxRowsAsync(string routingKey, Guid aggregateId) =>
        _factory.InScopeAsync(async sp => await sp.GetRequiredService<PlatformDbContext>().OutboxMessages
            .AsNoTracking()
            .Where(m => m.Type == routingKey && m.PayloadJson.Contains(aggregateId.ToString()))
            .ToListAsync());

    public void Dispose()
    {
        _stock.Dispose(); Clerk.Dispose(); Purchasing.Dispose(); Manager.Dispose();
    }
}