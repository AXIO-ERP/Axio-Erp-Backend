using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Api.IntegrationTests;

/// <summary>One line of a purchase request, as the tests write it: which product, how many, at what estimated cost.</summary>
public readonly record struct Want(Guid ProductId, int Quantity = 10, decimal Cost = 12.5m);

/// <summary>One line of a goods receipt: units of ONE order line. A tracked product adds a batch or the serial numbers of the units.</summary>
public readonly record struct Arrived(Guid OrderLineId, int Quantity, Guid? BatchId = null, IReadOnlyList<Guid>? Serials = null);

/// <summary>
/// The cast of an ordering story, all signed in through the real endpoints: the Week 4 purchasing desk (a clerk who asks, a buyer who orders,
/// a manager who approves) plus TWO receiving clerks (Manager + Warehouse scope: <c>purchasing.gr.create</c> and every inventory permission).
/// The second clerk exists for the race tests: two people at two loading docks. Every helper that expects success asserts it and prints the
/// body when it fails, like <see cref="StockDesk"/>.
/// </summary>
public sealed class OrderingDesk : IDisposable
{
    private readonly NexoraApiFactory _factory;

    private OrderingDesk(NexoraApiFactory factory, PurchasingDesk purchasing, StockDesk receiver, StockDesk otherReceiver)
    {
        _factory = factory; Purchasing = purchasing; Receiver = receiver; OtherReceiver = otherReceiver;
    }

    public PurchasingDesk Purchasing { get; }
    public StockDesk Receiver { get; }
    public StockDesk OtherReceiver { get; }

    public HttpClient Requester => Purchasing.Clerk.Client;      // Warehouse role: asks for goods
    public HttpClient Buyer => Purchasing.Purchasing.Client;      // Purchasing role: suppliers, orders, invoices. NOT receipts, NOT approvals
    public HttpClient Approver => Purchasing.Manager.Client;      // Manager + Purchasing scope

    public static async Task<OrderingDesk> OpenAsync(NexoraApiFactory factory) =>
        new(factory, await PurchasingDesk.OpenAsync(factory), await StockDesk.OpenAsync(factory), await StockDesk.OpenAsync(factory));

    public void Dispose()
    {
        Purchasing.Dispose(); Receiver.Dispose(); OtherReceiver.Dispose();
    }

    // ── Setting the scene ────────────────────────────────────────────────────────────────────

    public Task<Guid> NewProductAsync(bool batches = false, bool serials = false) => Receiver.NewProductAsync(batches: batches, serials: serials);
    public Task<Guid> NewWarehouseAsync() => Receiver.NewWarehouseAsync();

    public async Task<Guid> NewSupplierAsync(bool active = true)
    {
        var response = await Buyer.PostAsJsonAsync("/api/v1/suppliers", new { name = StockDesk.Unique("Supplier ") });
        await StockDesk.Succeeded(response, HttpStatusCode.Created);
        var id = (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();

        if (!active) await StockDesk.Succeeded(await Buyer.PostAsync($"/api/v1/suppliers/{id}/deactivate", null), HttpStatusCode.NoContent);
        return id;
    }

    /// <summary>A request created by the clerk, submitted, and (when <paramref name="approve"/>) approved by the manager. Returns its id.</summary>
    public async Task<Guid> NewRequestAsync(bool approve, params Want[] wants)
    {
        var lines = wants.Select(w => new { productId = w.ProductId, quantity = w.Quantity, estimatedUnitCost = w.Cost });
        var created = await Requester.PostAsJsonAsync("/api/v1/purchase-requests", new { lines, submitNow = true });
        await StockDesk.Succeeded(created, HttpStatusCode.Created);
        var id = (await created.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();

        if (approve) await StockDesk.Succeeded(await PurchasingDesk.ApproveAsync(Approver, id), HttpStatusCode.OK);
        return id;
    }

    public static Task<HttpResponseMessage> PostOrderAs(HttpClient as_, Guid requestId, Guid supplierId, object[]? terms = null, DateOnly? expected = null) =>
        as_.PostAsJsonAsync("/api/v1/purchase-orders", new { purchaseRequestId = requestId, supplierId, expectedDeliveryDate = expected, lines = terms });

    public Task<HttpResponseMessage> PostOrderAsync(Guid requestId, Guid supplierId, object[]? terms = null, DateOnly? expected = null) =>
        PostOrderAs(Buyer, requestId, supplierId, terms, expected);

    /// <summary>Orders an approved request. Asserts 201 and returns the order ("data").</summary>
    public async Task<JsonElement> NewOrderAsync(Guid requestId, Guid supplierId, object[]? terms = null)
    {
        var response = await PostOrderAsync(requestId, supplierId, terms);
        await StockDesk.Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data");
    }

    /// <summary>The whole way to an Issued order in one call: request, approval, supplier, order.</summary>
    public async Task<JsonElement> IssuedOrderAsync(params Want[] wants) =>
        await NewOrderAsync(await NewRequestAsync(approve: true, wants), await NewSupplierAsync());

    public static Guid LineOf(JsonElement order, Guid productId) =>
        order.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("productId").GetGuid() == productId).GetProperty("id").GetGuid();

    public static object[] Terms(Guid productId, decimal? unitPrice = null, bool allowOverReceipt = false) =>
        [new { productId, unitPrice, allowOverReceipt }];

    // ── Receiving ────────────────────────────────────────────────────────────────────────────

    public static Task<HttpResponseMessage> PostReceiptAsync(HttpClient as_, Guid orderId, Guid warehouseId, params Arrived[] lines) =>
        as_.PostAsJsonAsync("/api/v1/goods-receipts", new
        {
            purchaseOrderId = orderId,
            warehouseId,
            lines = lines.Select(l => new { purchaseOrderLineId = l.OrderLineId, quantity = l.Quantity, batchId = l.BatchId, serialNumberIds = l.Serials })
        });

    public Task<HttpResponseMessage> ReceiveAsync(Guid orderId, Guid warehouseId, params Arrived[] lines) =>
        PostReceiptAsync(Receiver.Http, orderId, warehouseId, lines);

    /// <summary>Asserts 201 and returns the receipt ("data").</summary>
    public async Task<JsonElement> ReceivedAsync(Guid orderId, Guid warehouseId, params Arrived[] lines)
    {
        var response = await ReceiveAsync(orderId, warehouseId, lines);
        await StockDesk.Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data");
    }

    public async Task<JsonElement> OrderAsync(Guid orderId) =>
        (await Buyer.GetFromJsonAsync<JsonElement>($"/api/v1/purchase-orders/{orderId}")).GetProperty("data");

    public async Task<string> OrderStatusAsync(Guid orderId) => (await OrderAsync(orderId)).GetProperty("status").GetString()!;

    public async Task<int> ReceiptCountAsync(Guid orderId) =>
        (await Receiver.Http.GetFromJsonAsync<JsonElement>($"/api/v1/goods-receipts?purchaseOrderId={orderId}&pageSize=100")).GetProperty("data").GetArrayLength();

    // ── Invoices ─────────────────────────────────────────────────────────────────────────────

    /// <summary>One invoice line for <paramref name="net"/>, so the totals add up: Amount = net + tax.</summary>
    public Task<HttpResponseMessage> PostInvoiceAsync(Guid orderId, string number, decimal net, decimal tax = 0m, decimal? declaredAmount = null, HttpClient? as_ = null) =>
        (as_ ?? Buyer).PostAsJsonAsync("/api/v1/supplier-invoices", new
        {
            purchaseOrderId = orderId,
            invoiceNumber = number,
            invoiceDate = DateOnly.FromDateTime(DateTime.UtcNow),
            dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)),
            taxAmount = tax,
            amount = declaredAmount ?? net + tax,
            lines = new[] { new { productId = (Guid?)null, description = "Goods per purchase order", quantity = 1, unitPrice = net, taxRate = 0m } }
        });

    public async Task<JsonElement> InvoicedAsync(Guid orderId, decimal net, decimal tax = 0m, string? number = null)
    {
        var response = await PostInvoiceAsync(orderId, number ?? StockDesk.Unique("INV-"), net, tax);
        await StockDesk.Succeeded(response, HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data");
    }

    // ── What the system wrote behind the scenes ──────────────────────────────────────────────

    public Task<List<OutboxMessage>> OutboxAsync(string routingKey, Guid aggregateId) => Purchasing.OutboxRowsAsync(routingKey, aggregateId);

    /// <summary>Audit rows read straight from the table: the API's audit endpoint is for the administrator, and these tests are about what was written.</summary>
    public Task<List<AuditLog>> AuditAsync(string action, string entityType, string entityId) =>
        _factory.InScopeAsync(async sp => await sp.GetRequiredService<PlatformDbContext>().AuditLogs.AsNoTracking()
            .Where(a => a.Action == action && a.EntityType == entityType && a.EntityId == entityId)
            .ToListAsync());

    public static async Task<string?> CodeAsync(HttpResponseMessage response) => await response.ErrorCodeAsync();
}