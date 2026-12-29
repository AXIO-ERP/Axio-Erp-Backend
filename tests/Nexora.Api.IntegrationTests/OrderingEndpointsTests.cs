using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Nexora.Domain.Identity;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// Week 5, Milestone 4: purchase orders, goods receipts and supplier invoices, through the real HTTP pipeline and a real SQL Server.
/// The tests that matter most are the ones about the receipt: it changes TWO modules (Purchasing's order, Inventory's stock) and must
/// either change both or neither, even when two clerks receive at the same moment.
/// </summary>
[Collection("api")]
public sealed class OrderingEndpointsTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private OrderingDesk _desk = null!;

    public async Task InitializeAsync() => _desk = await OrderingDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    private static Guid IdOf(JsonElement e) => e.GetProperty("id").GetGuid();
    private static string Str(JsonElement e, string name) => e.GetProperty(name).GetString()!;
    private static int Int(JsonElement e, string name) => e.GetProperty(name).GetInt32();
    private static decimal Dec(JsonElement e, string name) => e.GetProperty(name).GetDecimal();
    private static JsonElement LineFor(JsonElement order, Guid productId) =>
        order.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("productId").GetGuid() == productId);

    private static async Task<List<string?>> FieldsAsync(HttpResponseMessage response) => await StockDesk.ErrorFieldsAsync(response);

    // ═════════════════════════════════════════════ Purchase orders ═════════════════════════════════════════════

    [Fact]
    public async Task An_approved_request_becomes_an_issued_order_priced_from_its_estimates()
    {
        var a = await _desk.NewProductAsync();
        var b = await _desk.NewProductAsync();
        var request = await _desk.NewRequestAsync(approve: true, new Want(a, 10, 12.5m), new Want(b, 4, 30m));
        var supplier = await _desk.NewSupplierAsync();

        var order = await _desk.NewOrderAsync(request, supplier);

        Str(order, "status").Should().Be("Issued");
        Str(order, "poNumber").Should().MatchRegex(@"^PO-\d{6}$");
        order.GetProperty("purchaseRequestId").GetGuid().Should().Be(request);
        order.GetProperty("supplierId").GetGuid().Should().Be(supplier);
        Str(order, "supplierName").Should().StartWith("Supplier ");
        Str(order, "currencyCode").Should().Be("USD");
        Dec(order, "totalAmount").Should().Be(245m, "10 x 12.50 + 4 x 30.00");
        Dec(order, "receivedValue").Should().Be(0m);
        order.GetProperty("createdByUserId").GetGuid().Should().Be(_desk.Purchasing.Purchasing.UserId);

        var lines = order.GetProperty("lines").EnumerateArray().ToList();
        lines.Should().HaveCount(2);
        lines.Should().OnlyContain(l => l.GetProperty("quantityReceived").GetInt32() == 0 && !l.GetProperty("allowOverReceipt").GetBoolean());
        Dec(LineFor(order, b), "unitPrice").Should().Be(30m);
        Console.WriteLine(order.GetRawText());
        lines.Select(l => l.GetProperty("productSku").GetString()).Should().OnlyContain(s => !string.IsNullOrEmpty(s), "SKU and name come from Inventory's lookup");
    }

    [Fact]
    public async Task Order_numbers_are_unique_and_increase()
    {
        var first = await _desk.IssuedOrderAsync(new Want(await _desk.NewProductAsync()));
        var second = await _desk.IssuedOrderAsync(new Want(await _desk.NewProductAsync()));

        Str(first, "poNumber").Should().NotBe(Str(second, "poNumber"));
        string.CompareOrdinal(Str(second, "poNumber"), Str(first, "poNumber")).Should().BeGreaterThan(0, "numbers come from a SQL sequence");
    }

    [Fact]
    public async Task A_line_can_carry_its_own_price_and_an_over_receipt_allowance()
    {
        var product = await _desk.NewProductAsync();
        var request = await _desk.NewRequestAsync(approve: true, new Want(product, 10, 12.5m));

        var order = await _desk.NewOrderAsync(request, await _desk.NewSupplierAsync(), OrderingDesk.Terms(product, unitPrice: 20m, allowOverReceipt: true));

        Dec(order, "totalAmount").Should().Be(200m, "the negotiated price replaces the estimate");
        Dec(LineFor(order, product), "unitPrice").Should().Be(20m);
        LineFor(order, product).GetProperty("allowOverReceipt").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Terms_for_a_product_that_is_not_on_the_request_are_a_400_and_the_same_product_twice_a_422()
    {
        var product = await _desk.NewProductAsync();
        var request = await _desk.NewRequestAsync(approve: true, new Want(product));
        var supplier = await _desk.NewSupplierAsync();

        var stranger = await _desk.PostOrderAsync(request, supplier, OrderingDesk.Terms(Guid.NewGuid()));
        stranger.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(stranger)).Should().Contain(f => f!.Contains("productId", StringComparison.OrdinalIgnoreCase));

        var twice = await _desk.PostOrderAsync(request, supplier, [new { productId = product }, new { productId = product }]);
        twice.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(twice)).Should().Be("PO_TERMS_DUPLICATE_PRODUCT");
    }

    [Fact]
    public async Task Only_an_approved_request_can_be_ordered()
    {
        var pending = await _desk.NewRequestAsync(approve: false, new Want(await _desk.NewProductAsync()));

        var response = await _desk.PostOrderAsync(pending, await _desk.NewSupplierAsync());

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(response)).Should().Be("PO_REQUEST_NOT_APPROVED");
    }

    [Fact]
    public async Task A_request_has_at_most_one_order_even_after_that_order_was_cancelled()
    {
        var request = await _desk.NewRequestAsync(approve: true, new Want(await _desk.NewProductAsync()));
        var first = await _desk.NewOrderAsync(request, await _desk.NewSupplierAsync());

        var second = await _desk.PostOrderAsync(request, await _desk.NewSupplierAsync());
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await OrderingDesk.CodeAsync(second)).Should().Be("PR_ALREADY_ORDERED");

        // Schema v2 draws PR to PO as 1:0..1. A cancelled order still occupies the slot: the honest consequence, stated in the guide.
        await StockDesk.Succeeded(await _desk.Buyer.PostAsync($"/api/v1/purchase-orders/{IdOf(first)}/cancel", null), HttpStatusCode.OK);
        (await _desk.PostOrderAsync(request, await _desk.NewSupplierAsync())).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Unknown_ids_are_a_400_an_inactive_supplier_a_422_and_a_discontinued_product_a_409()
    {
        var product = await _desk.NewProductAsync();
        var request = await _desk.NewRequestAsync(approve: true, new Want(product));

        var noRequest = await _desk.PostOrderAsync(Guid.NewGuid(), await _desk.NewSupplierAsync());
        noRequest.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(noRequest)).Should().Contain(f => f!.Equals("purchaseRequestId", StringComparison.OrdinalIgnoreCase));

        var noSupplier = await _desk.PostOrderAsync(request, Guid.NewGuid());
        noSupplier.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(noSupplier)).Should().Contain(f => f!.Equals("supplierId", StringComparison.OrdinalIgnoreCase));

        var inactive = await _desk.PostOrderAsync(request, await _desk.NewSupplierAsync(active: false));
        inactive.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(inactive)).Should().Be("SUPPLIER_INACTIVE");

        (await _desk.Purchasing.DeactivateProductAsync(product)).StatusCode.Should().Be(HttpStatusCode.OK);
        var discontinued = await _desk.PostOrderAsync(request, await _desk.NewSupplierAsync());
        discontinued.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await OrderingDesk.CodeAsync(discontinued)).Should().Be("PRODUCT_INACTIVE");
    }

    [Fact]
    public async Task Creating_an_order_writes_one_outbox_row_and_audit_rows()
    {
        var order = await _desk.IssuedOrderAsync(new Want(await _desk.NewProductAsync(), 8, 10m));
        var id = IdOf(order);

        var row = (await _desk.OutboxAsync("purchasing.po.created", id)).Should().ContainSingle().Subject;
        row.ProcessedAtUtc.Should().BeNull();
        var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
        payload.GetProperty("purchaseOrderId").GetGuid().Should().Be(id);
        Str(payload, "poNumber").Should().Be(Str(order, "poNumber"));
        Dec(payload, "totalAmount").Should().Be(80m);
        Int(payload, "lineCount").Should().Be(1);

        (await _desk.AuditAsync("PurchaseOrder.Created", "PurchaseOrder", id.ToString())).Should().ContainSingle();
    }

    [Fact]
    public async Task The_buyer_and_the_receiving_clerk_can_read_orders_but_only_the_buyer_can_create_them()
    {
        var request = await _desk.NewRequestAsync(approve: true, new Want(await _desk.NewProductAsync()));
        var supplier = await _desk.NewSupplierAsync();

        (await OrderingDesk.PostOrderAs(_desk.Requester, request, supplier)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the Warehouse role does not order");
        (await OrderingDesk.PostOrderAs(_desk.Receiver.Http, request, supplier)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a warehouse manager receives; he does not buy");

        var order = await _desk.NewOrderAsync(request, supplier);
        (await _desk.Receiver.Http.GetAsync($"/api/v1/purchase-orders/{IdOf(order)}")).StatusCode.Should().Be(HttpStatusCode.OK, "the receiver must see what was ordered (🟧 PoRead)");
        (await _desk.Requester.GetAsync($"/api/v1/purchase-orders/{IdOf(order)}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await factory.NewClient().GetAsync("/api/v1/purchase-orders")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_order_nobody_received_against_can_be_cancelled_once_and_then_nothing_can_be_received()
    {
        var order = await _desk.IssuedOrderAsync(new Want(await _desk.NewProductAsync()));
        var id = IdOf(order);

        (await _desk.Receiver.Http.PostAsync($"/api/v1/purchase-orders/{id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _desk.Buyer.PostAsync($"/api/v1/purchase-orders/{Guid.NewGuid()}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var cancelled = await _desk.Buyer.PostAsync($"/api/v1/purchase-orders/{id}/cancel", null);
        await StockDesk.Succeeded(cancelled, HttpStatusCode.OK);
        Str((await cancelled.ReadJsonAsync()).GetProperty("data"), "status").Should().Be("Cancelled");

        var again = await _desk.Buyer.PostAsync($"/api/v1/purchase-orders/{id}/cancel", null);
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(again)).Should().Be("PO_NOT_CANCELLABLE");

        var line = OrderingDesk.LineOf(order, order.GetProperty("lines")[0].GetProperty("productId").GetGuid());
        var receive = await _desk.ReceiveAsync(id, await _desk.NewWarehouseAsync(), new Arrived(line, 1));
        receive.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(receive)).Should().Be("PO_NOT_RECEIVABLE");
    }

    [Fact]
    public async Task An_order_that_has_received_something_can_no_longer_be_cancelled()
    {
        var product = await _desk.NewProductAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        await _desk.ReceivedAsync(IdOf(order), await _desk.NewWarehouseAsync(), new Arrived(OrderingDesk.LineOf(order, product), 1));

        var response = await _desk.Buyer.PostAsync($"/api/v1/purchase-orders/{IdOf(order)}/cancel", null);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(response)).Should().Be("PO_NOT_CANCELLABLE");
        (await _desk.OrderStatusAsync(IdOf(order))).Should().Be("PartiallyReceived");
    }

    [Fact]
    public async Task The_order_list_filters_by_supplier_and_status_and_sorts_by_number()
    {
        var supplier = await _desk.NewSupplierAsync();
        var kept = await _desk.NewOrderAsync(await _desk.NewRequestAsync(true, new Want(await _desk.NewProductAsync())), supplier);
        var dropped = await _desk.NewOrderAsync(await _desk.NewRequestAsync(true, new Want(await _desk.NewProductAsync())), supplier);
        await StockDesk.Succeeded(await _desk.Buyer.PostAsync($"/api/v1/purchase-orders/{IdOf(dropped)}/cancel", null), HttpStatusCode.OK);

        async Task<List<Guid>> ListAsync(string query) =>
            (await _desk.Buyer.GetFromJsonAsync<JsonElement>($"/api/v1/purchase-orders?supplierId={supplier}&pageSize=100{query}"))
                .GetProperty("data").EnumerateArray().Select(IdOf).ToList();

        (await ListAsync("&status=Cancelled")).Should().Equal(IdOf(dropped));
        (await ListAsync("&status=Issued")).Should().Equal(IdOf(kept));
        (await ListAsync("&sort=-number")).Should().Equal(IdOf(dropped), IdOf(kept));
        (await _desk.Buyer.GetAsync("/api/v1/purchase-orders?sort=colour")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ═════════════════════════════════════════════ Goods receipts ═════════════════════════════════════════════

    [Fact]
    public async Task A_receipt_updates_the_order_the_stock_and_the_ledger_together_and_the_second_one_completes_the_order()
    {
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10, 12.5m));
        var orderId = IdOf(order);
        var line = OrderingDesk.LineOf(order, product);

        var first = await _desk.ReceivedAsync(orderId, warehouse, new Arrived(line, 4));

        Str(first, "receiptNumber").Should().MatchRegex(@"^GR-\d{6}$");
        Str(first, "purchaseOrderStatus").Should().Be("PartiallyReceived");
        Int(first, "totalQuantity").Should().Be(4);
        first.GetProperty("receivedByUserId").GetGuid().Should().Be(_desk.Receiver.UserId, "the receiver is the caller, never a field of the body");
        first.GetProperty("warehouseId").GetGuid().Should().Be(warehouse);
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(4);

        var movement = (await _desk.Receiver.MovementsAsync(product, warehouse)).Should().ContainSingle().Subject;
        Str(movement, "movementType").Should().Be("Receipt");
        Int(movement, "quantity").Should().Be(4);
        Str(movement, "referenceType").Should().Be("GoodsReceipt");
        movement.GetProperty("referenceId").GetGuid().Should().Be(IdOf(first));

        var afterFirst = await _desk.OrderAsync(orderId);
        Str(afterFirst, "status").Should().Be("PartiallyReceived");
        Int(LineFor(afterFirst, product), "quantityReceived").Should().Be(4);
        Int(LineFor(afterFirst, product), "quantityOutstanding").Should().Be(6);
        Dec(afterFirst, "receivedValue").Should().Be(50m);

        var second = await _desk.ReceivedAsync(orderId, warehouse, new Arrived(line, 6));
        Str(second, "purchaseOrderStatus").Should().Be("FullyReceived");
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(10);
        (await _desk.OrderStatusAsync(orderId)).Should().Be("FullyReceived");
        Dec(await _desk.OrderAsync(orderId), "receivedValue").Should().Be(125m);
        (await _desk.ReceiptCountAsync(orderId)).Should().Be(2);

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_receipt_writes_its_announcement_to_the_outbox_and_its_audit_rows_in_the_same_transaction()
    {
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        var orderId = IdOf(order);
        var line = OrderingDesk.LineOf(order, product);

        var partial = await _desk.ReceivedAsync(orderId, warehouse, new Arrived(line, 4));
        var rest = await _desk.ReceivedAsync(orderId, warehouse, new Arrived(line, 6));

        var rows = (await _desk.OutboxAsync("purchasing.gr.received", orderId)).OrderBy(r => r.CreatedAtUtc).ToList();
        rows.Should().HaveCount(2, "one announcement per receipt");
        var payloads = rows.Select(r => JsonDocument.Parse(r.PayloadJson).RootElement).ToList();
        payloads.Select(p => p.GetProperty("purchaseOrderFullyReceived").GetBoolean()).Should().Equal(false, true);
        payloads[0].GetProperty("goodsReceiptId").GetGuid().Should().Be(IdOf(partial));
        payloads[1].GetProperty("goodsReceiptId").GetGuid().Should().Be(IdOf(rest));
        var firstLine = payloads[0].GetProperty("lines").EnumerateArray().Single();
        firstLine.GetProperty("productId").GetGuid().Should().Be(product);
        Int(firstLine, "quantity").Should().Be(4);

        (await _desk.AuditAsync("GoodsReceipt.Recorded", "GoodsReceipt", IdOf(partial).ToString())).Should().ContainSingle();
        (await _desk.AuditAsync("GoodsReceipt.Recorded", "PurchaseOrder", orderId.ToString())).Should().HaveCount(2, "the order changed twice");
        var stockRow = (await _desk.AuditAsync("StockItem.Updated", "StockItem", $"{product}:{warehouse}")).OrderBy(a => a.Id).First();
        stockRow.NewValues.Should().Contain("\"QuantityReceived\":4");
    }

    [Fact]
    public async Task More_than_was_ordered_is_a_422_and_books_nothing_unless_the_line_allows_over_receipt()
    {
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        var line = OrderingDesk.LineOf(order, product);

        var tooMany = await _desk.ReceiveAsync(IdOf(order), warehouse, new Arrived(line, 11));

        tooMany.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(tooMany)).Should().Be("GR_EXCEEDS_ORDERED");
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(0);
        (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(0);
        (await _desk.OrderStatusAsync(IdOf(order))).Should().Be("Issued");

        var request = await _desk.NewRequestAsync(approve: true, new Want(product, 10));
        var generous = await _desk.NewOrderAsync(request, await _desk.NewSupplierAsync(), OrderingDesk.Terms(product, allowOverReceipt: true));
        var receipt = await _desk.ReceivedAsync(IdOf(generous), warehouse, new Arrived(OrderingDesk.LineOf(generous, product), 12));

        Str(receipt, "purchaseOrderStatus").Should().Be("FullyReceived");
        var after = await _desk.OrderAsync(IdOf(generous));
        Int(LineFor(after, product), "quantityReceived").Should().Be(12);
        Int(LineFor(after, product), "quantityOutstanding").Should().Be(0);
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(12);
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Several_receipt_lines_for_one_order_line_are_added_up_before_the_limit_is_checked()
    {
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        var line = OrderingDesk.LineOf(order, product);

        var over = await _desk.ReceiveAsync(IdOf(order), warehouse, new Arrived(line, 6), new Arrived(line, 5));
        over.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(over)).Should().Be("GR_EXCEEDS_ORDERED");

        var exact = await _desk.ReceivedAsync(IdOf(order), warehouse, new Arrived(line, 6), new Arrived(line, 4));
        Int(exact, "totalQuantity").Should().Be(10);
        exact.GetProperty("lines").GetArrayLength().Should().Be(2);
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(10);
    }

    [Fact]
    public async Task Bad_input_is_a_400_or_a_422_and_changes_nothing()
    {
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        var orderId = IdOf(order);
        var line = OrderingDesk.LineOf(order, product);

        var noLines = await _desk.ReceiveAsync(orderId, warehouse);
        noLines.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(noLines)).Should().Contain(f => f!.Contains("lines", StringComparison.OrdinalIgnoreCase));

        var zero = await _desk.ReceiveAsync(orderId, warehouse, new Arrived(line, 0));
        zero.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var stranger = await _desk.ReceiveAsync(orderId, warehouse, new Arrived(Guid.NewGuid(), 1));
        stranger.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(stranger)).Should().Be("GR_LINE_NOT_ON_ORDER");

        var noOrder = await _desk.ReceiveAsync(Guid.NewGuid(), warehouse, new Arrived(line, 1));
        noOrder.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(noOrder)).Should().Contain(f => f!.Equals("purchaseOrderId", StringComparison.OrdinalIgnoreCase));

        (await _desk.ReceiptCountAsync(orderId)).Should().Be(0);
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(0);
    }

    [Fact]
    public async Task The_warehouse_must_exist_and_be_active()
    {
        var product = await _desk.NewProductAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        var line = OrderingDesk.LineOf(order, product);

        var unknown = await _desk.ReceiveAsync(IdOf(order), Guid.NewGuid(), new Arrived(line, 1));
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(unknown)).Should().Contain(f => f!.Equals("warehouseId", StringComparison.OrdinalIgnoreCase));

        var closed = await _desk.NewWarehouseAsync();
        await StockDesk.Succeeded(await _desk.Receiver.Http.PostAsync($"/api/v1/warehouses/{closed}/deactivate", null), HttpStatusCode.OK);
        var inactive = await _desk.ReceiveAsync(IdOf(order), closed, new Arrived(line, 1));
        inactive.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await OrderingDesk.CodeAsync(inactive)).Should().Be("WAREHOUSE_INACTIVE");

        (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(0);
    }

    [Fact]
    public async Task Only_the_receiving_side_can_record_a_receipt_and_everyone_with_goods_receipt_read_can_look()
    {
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, 10));
        var line = new Arrived(OrderingDesk.LineOf(order, product), 1);

        foreach (var outsider in new[] { _desk.Buyer, _desk.Approver, _desk.Requester })
            (await OrderingDesk.PostReceiptAsync(outsider, IdOf(order), warehouse, line)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var receipt = await _desk.ReceivedAsync(IdOf(order), warehouse, line);

        foreach (var reader in new[] { _desk.Buyer, _desk.Requester })
            (await reader.GetAsync($"/api/v1/goods-receipts/{IdOf(receipt)}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _desk.Buyer.GetAsync($"/api/v1/goods-receipts/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _desk.Buyer.GetAsync("/api/v1/goods-receipts?sort=colour")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(1, "the three forbidden attempts recorded nothing");
    }

    // ═════════════════════════════════════════ Batches and serial numbers ═════════════════════════════════════════

    [Fact]
    public async Task A_batch_tracked_product_must_arrive_with_a_batch_and_each_batch_is_its_own_movement()
    {
        var milk = await _desk.NewProductAsync(batches: true);
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(milk, 10));
        var line = OrderingDesk.LineOf(order, milk);

        var missing = await _desk.ReceiveAsync(IdOf(order), warehouse, new Arrived(line, 10));
        missing.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(missing)).Should().Be("BATCH_REQUIRED");
        (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(0);

        var lotA = await _desk.Receiver.NewBatchAsync(milk);
        var lotB = await _desk.Receiver.NewBatchAsync(milk);
        var receipt = await _desk.ReceivedAsync(IdOf(order), warehouse, new Arrived(line, 6, lotA), new Arrived(line, 4, lotB));

        receipt.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("batchId").GetGuid()).Should().BeEquivalentTo(new[] { lotA, lotB });
        var movements = await _desk.Receiver.MovementsAsync(milk, warehouse);
        movements.Should().HaveCount(2);
        movements.Select(m => m.GetProperty("batchId").GetGuid()).Should().BeEquivalentTo(new[] { lotA, lotB });
        (await _desk.Receiver.LevelAsync(milk, warehouse)).OnHand.Should().Be(10);
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_serial_tracked_product_arrives_one_movement_per_unit_and_the_serials_end_up_in_stock()
    {
        var phone = await _desk.NewProductAsync(serials: true);
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(phone, 3, 400m));
        var line = OrderingDesk.LineOf(order, phone);
        var serials = await _desk.Receiver.NewSerialsAsync(phone, StockDesk.Unique("IMEI", 8), StockDesk.Unique("IMEI", 8), StockDesk.Unique("IMEI", 8));

        var missing = await _desk.ReceiveAsync(IdOf(order), warehouse, new Arrived(line, 3));
        missing.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(missing)).Should().Be("SERIAL_REQUIRED");

        var mismatch = await _desk.ReceiveAsync(IdOf(order), warehouse, new Arrived(line, 3, Serials: serials.Take(2).ToList()));
        mismatch.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(mismatch)).Should().Be("GR_SERIALS_MISMATCH");

        var receipt = await _desk.ReceivedAsync(IdOf(order), warehouse, new Arrived(line, 3, Serials: serials));

        receipt.GetProperty("lines")[0].GetProperty("serialNumberIds").EnumerateArray().Select(s => s.GetGuid()).Should().BeEquivalentTo(serials);
        var movements = await _desk.Receiver.MovementsAsync(phone, warehouse);
        movements.Should().HaveCount(3, "each physical unit is its own row in the ledger");
        movements.Should().OnlyContain(m => m.GetProperty("quantity").GetInt32() == 1);
        (await _desk.Receiver.LevelAsync(phone, warehouse)).OnHand.Should().Be(3);
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task A_serial_number_that_is_already_in_stock_cannot_arrive_again_and_the_whole_receipt_is_undone()
    {
        var phone = await _desk.NewProductAsync(serials: true);
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(phone, 2, 400m));
        var serials = await _desk.Receiver.NewSerialsAsync(phone, StockDesk.Unique("IMEI", 8), StockDesk.Unique("IMEI", 8));
        await _desk.Receiver.StockAsync(phone, warehouse, 1, serialId: serials[0]);          // one of the two is already here

        var response = await _desk.ReceiveAsync(IdOf(order), warehouse, new Arrived(OrderingDesk.LineOf(order, phone), 2, Serials: serials));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await OrderingDesk.CodeAsync(response)).Should().Be("SERIAL_ALREADY_IN_STOCK");
        (await _desk.Receiver.LevelAsync(phone, warehouse)).OnHand.Should().Be(1, "the second serial must not have slipped in");
        (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(0);
        (await _desk.OrderStatusAsync(IdOf(order))).Should().Be("Issued");
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    // ═════════════════════════════════════════ One transaction, two modules ═════════════════════════════════════════

    [Fact]
    public async Task When_the_stock_side_refuses_the_second_line_the_first_line_is_not_booked_and_nothing_is_announced()
    {
        // The test the whole week is about. Line 1 is a plain product: Inventory would accept it. Line 2 needs a batch and gets none: Inventory
        // refuses it AFTER line 1's movement and balance were already changed in the tracker. Both modules must end up exactly as before.
        var plain = await _desk.NewProductAsync();
        var perishable = await _desk.NewProductAsync(batches: true);
        var warehouse = await _desk.NewWarehouseAsync();
        var order = await _desk.IssuedOrderAsync(new Want(plain, 5), new Want(perishable, 5));
        var orderId = IdOf(order);

        var response = await _desk.ReceiveAsync(orderId, warehouse,
            new Arrived(OrderingDesk.LineOf(order, plain), 5), new Arrived(OrderingDesk.LineOf(order, perishable), 5));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(response)).Should().Be("BATCH_REQUIRED");

        (await _desk.Receiver.LevelAsync(plain, warehouse)).OnHand.Should().Be(0, "line 1 was undone with line 2");
        (await _desk.Receiver.MovementsAsync(plain, warehouse)).Should().BeEmpty();
        (await _desk.ReceiptCountAsync(orderId)).Should().Be(0);
        var after = await _desk.OrderAsync(orderId);
        Str(after, "status").Should().Be("Issued");
        after.GetProperty("lines").EnumerateArray().Should().OnlyContain(l => l.GetProperty("quantityReceived").GetInt32() == 0);
        (await _desk.OutboxAsync("purchasing.gr.received", orderId)).Should().BeEmpty("an announcement is written only by a receipt that committed");
        (await _desk.AuditAsync("StockItem.Updated", "StockItem", $"{plain}:{warehouse}")).Should().BeEmpty("and so is its audit trail");

        // And nothing was left behind that would block the correct attempt.
        var batch = await _desk.Receiver.NewBatchAsync(perishable);
        var retried = await _desk.ReceivedAsync(orderId, warehouse,
            new Arrived(OrderingDesk.LineOf(order, plain), 5), new Arrived(OrderingDesk.LineOf(order, perishable), 5, batch));
        Str(retried, "purchaseOrderStatus").Should().Be("FullyReceived");
        (await _desk.Receiver.LevelAsync(plain, warehouse)).OnHand.Should().Be(5);
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Two_clerks_receiving_the_whole_order_at_the_same_instant_produce_exactly_one_receipt()
    {
        for (var round = 0; round < 3; round++)
        {
            var product = await _desk.NewProductAsync();
            var warehouse = await _desk.NewWarehouseAsync();
            var order = await _desk.IssuedOrderAsync(new Want(product, 10));
            var arrived = new Arrived(OrderingDesk.LineOf(order, product), 10);

            var responses = await Task.WhenAll(
                OrderingDesk.PostReceiptAsync(_desk.Receiver.Http, IdOf(order), warehouse, arrived),
                OrderingDesk.PostReceiptAsync(_desk.OtherReceiver.Http, IdOf(order), warehouse, arrived));

            responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1, $"round {round}: ten ordered, ten arrived, one winner");
            foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
            {
                // Retried once from a clean slate it sees a complete order (422); if it lost the race a second time it is a polite 409. Never a 500.
                loser.StatusCode.Should().BeOneOf(HttpStatusCode.UnprocessableEntity, HttpStatusCode.Conflict);
                (await OrderingDesk.CodeAsync(loser)).Should().BeOneOf("GR_EXCEEDS_ORDERED", "PO_NOT_RECEIVABLE", "CONCURRENCY_CONFLICT");
            }

            (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(10, "stock never exceeds what the order allowed");
            (await _desk.OrderStatusAsync(IdOf(order))).Should().Be("FullyReceived");
            (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(1);
            (await _desk.OutboxAsync("purchasing.gr.received", IdOf(order))).Should().HaveCount(1);
        }

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Two_clerks_receiving_different_parts_of_one_order_at_the_same_instant_both_succeed()
    {
        for (var round = 0; round < 3; round++)
        {
            var product = await _desk.NewProductAsync();
            var warehouse = await _desk.NewWarehouseAsync();
            var order = await _desk.IssuedOrderAsync(new Want(product, 10));
            var four = new Arrived(OrderingDesk.LineOf(order, product), 4);

            var responses = await Task.WhenAll(
                OrderingDesk.PostReceiptAsync(_desk.Receiver.Http, IdOf(order), warehouse, four),
                OrderingDesk.PostReceiptAsync(_desk.OtherReceiver.Http, IdOf(order), warehouse, four));

            responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created, $"round {round}: the loser is retried once and then fits");
            (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(8);
            Int(LineFor(await _desk.OrderAsync(IdOf(order)), product), "quantityReceived").Should().Be(8);
            (await _desk.OrderStatusAsync(IdOf(order))).Should().Be("PartiallyReceived");
            (await _desk.ReceiptCountAsync(IdOf(order))).Should().Be(2);
        }

        await LedgerAudit.AssertConsistentAsync(factory);
    }

    [Fact]
    public async Task Two_different_orders_for_one_product_received_into_one_warehouse_at_the_same_instant_both_reach_the_stock()
    {
        // No shared order row here: the clash is on the StockItem's RowVersion, in the OTHER module.
        var product = await _desk.NewProductAsync();
        var warehouse = await _desk.NewWarehouseAsync();
        var one = await _desk.IssuedOrderAsync(new Want(product, 5));
        var two = await _desk.IssuedOrderAsync(new Want(product, 5));

        var responses = await Task.WhenAll(
            OrderingDesk.PostReceiptAsync(_desk.Receiver.Http, IdOf(one), warehouse, new Arrived(OrderingDesk.LineOf(one, product), 5)),
            OrderingDesk.PostReceiptAsync(_desk.OtherReceiver.Http, IdOf(two), warehouse, new Arrived(OrderingDesk.LineOf(two, product), 5)));

        responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created);
        (await _desk.Receiver.LevelAsync(product, warehouse)).OnHand.Should().Be(10);
        (await _desk.OrderStatusAsync(IdOf(one))).Should().Be("FullyReceived");
        (await _desk.OrderStatusAsync(IdOf(two))).Should().Be("FullyReceived");
        await LedgerAudit.AssertConsistentAsync(factory);
    }

    // ═════════════════════════════════════════════ Supplier invoices ═════════════════════════════════════════════

    private async Task<JsonElement> ReceivedOrderAsync(int ordered = 10, int received = 4, decimal price = 12.5m)
    {
        var product = await _desk.NewProductAsync();
        var order = await _desk.IssuedOrderAsync(new Want(product, ordered, price));
        await _desk.ReceivedAsync(IdOf(order), await _desk.NewWarehouseAsync(), new Arrived(OrderingDesk.LineOf(order, product), received));
        return order;
    }

    [Fact]
    public async Task An_invoice_for_goods_that_arrived_is_recorded_pending_with_the_orders_supplier_and_announced()
    {
        var order = await ReceivedOrderAsync();         // 4 of 10 at 12.50 are in: 50.00 worth

        var invoice = await _desk.InvoicedAsync(IdOf(order), net: 50m, tax: 5m);

        Str(invoice, "status").Should().Be("Pending");
        Str(invoice, "sourceType").Should().Be("Manual");
        Str(invoice, "currencyCode").Should().Be("USD");
        Dec(invoice, "amount").Should().Be(55m);
        Dec(invoice, "taxAmount").Should().Be(5m);
        invoice.GetProperty("supplierId").GetGuid().Should().Be(order.GetProperty("supplierId").GetGuid(), "the supplier is never typed: it is the order's");
        Str(invoice, "poNumber").Should().Be(Str(order, "poNumber"));
        invoice.GetProperty("createdByUserId").GetGuid().Should().Be(_desk.Purchasing.Purchasing.UserId);
        invoice.GetProperty("lines").GetArrayLength().Should().Be(1);

        var row = (await _desk.OutboxAsync("purchasing.invoice.recorded", IdOf(invoice))).Should().ContainSingle().Subject;
        var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
        Dec(payload, "amount").Should().Be(55m);
        Dec(payload, "taxAmount").Should().Be(5m);
        Dec(payload, "receivedValue").Should().Be(50m, "what has arrived so far is worth 50.00 at the order's prices");
        payload.GetProperty("purchaseOrderId").GetGuid().Should().Be(IdOf(order));
        (await _desk.AuditAsync("SupplierInvoice.Recorded", "SupplierInvoice", IdOf(invoice).ToString())).Should().ContainSingle();
    }

    [Fact]
    public async Task An_invoice_needs_a_receipt_and_its_totals_must_add_up()
    {
        var untouched = await _desk.IssuedOrderAsync(new Want(await _desk.NewProductAsync(), 10, 12.5m));
        var noReceipt = await _desk.PostInvoiceAsync(IdOf(untouched), StockDesk.Unique("INV-"), 50m);
        noReceipt.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(noReceipt)).Should().Be("INVOICE_NO_RECEIPT");

        var order = await ReceivedOrderAsync();
        var wrong = await _desk.PostInvoiceAsync(IdOf(order), StockDesk.Unique("INV-"), net: 50m, tax: 5m, declaredAmount: 100m);
        wrong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await OrderingDesk.CodeAsync(wrong)).Should().Be("INVOICE_TOTAL_MISMATCH");

        var unknownOrder = await _desk.PostInvoiceAsync(Guid.NewGuid(), StockDesk.Unique("INV-"), 50m);
        unknownOrder.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await FieldsAsync(unknownOrder)).Should().Contain(f => f!.Equals("purchaseOrderId", StringComparison.OrdinalIgnoreCase));

        var blankNumber = await _desk.PostInvoiceAsync(IdOf(order), " ", 50m);
        blankNumber.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_supplier_cannot_bill_the_same_invoice_number_twice_but_two_suppliers_may_use_the_same_number()
    {
        var order = await ReceivedOrderAsync();
        var number = StockDesk.Unique("INV-");
        await _desk.InvoicedAsync(IdOf(order), 50m, number: number);

        var duplicate = await _desk.PostInvoiceAsync(IdOf(order), number, 50m);
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await OrderingDesk.CodeAsync(duplicate)).Should().Be("INVOICE_DUPLICATE");

        var otherSupplier = await ReceivedOrderAsync();
        (await _desk.PostInvoiceAsync(IdOf(otherSupplier), number, 50m)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_pending_invoice_is_paid_or_disputed_exactly_once()
    {
        var order = await ReceivedOrderAsync();
        var toPay = IdOf(await _desk.InvoicedAsync(IdOf(order), 50m));
        var toDispute = IdOf(await _desk.InvoicedAsync(IdOf(order), 25m));

        var paid = await _desk.Buyer.PostAsync($"/api/v1/supplier-invoices/{toPay}/pay", null);
        await StockDesk.Succeeded(paid, HttpStatusCode.OK);
        var data = (await paid.ReadJsonAsync()).GetProperty("data");
        Str(data, "status").Should().Be("Paid");
        data.GetProperty("paidAtUtc").ValueKind.Should().Be(JsonValueKind.String);

        foreach (var verb in new[] { "pay", "dispute" })
        {
            var again = await _desk.Buyer.PostAsync($"/api/v1/supplier-invoices/{toPay}/{verb}", null);
            again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await OrderingDesk.CodeAsync(again)).Should().Be("INVOICE_NOT_PENDING");
        }

        var disputed = await _desk.Buyer.PostAsync($"/api/v1/supplier-invoices/{toDispute}/dispute", null);
        await StockDesk.Succeeded(disputed, HttpStatusCode.OK);
        Str((await disputed.ReadJsonAsync()).GetProperty("data"), "status").Should().Be("Disputed");
        (await _desk.Buyer.PostAsync($"/api/v1/supplier-invoices/{toDispute}/pay", null)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await _desk.Buyer.PostAsync($"/api/v1/supplier-invoices/{Guid.NewGuid()}/pay", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Finance_and_the_buyer_handle_invoices_but_the_warehouse_side_cannot()
    {
        var order = await ReceivedOrderAsync();
        using var finance = await factory.SignedInAsync(RoleNames.Finance);

        (await _desk.PostInvoiceAsync(IdOf(order), StockDesk.Unique("INV-"), 50m, as_: finance.Client)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _desk.PostInvoiceAsync(IdOf(order), StockDesk.Unique("INV-"), 50m, as_: _desk.Receiver.Http)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _desk.PostInvoiceAsync(IdOf(order), StockDesk.Unique("INV-"), 50m, as_: _desk.Requester)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await finance.Client.GetAsync("/api/v1/supplier-invoices")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _desk.Receiver.Http.GetAsync("/api/v1/supplier-invoices")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_invoice_list_filters_by_status_supplier_and_order_and_rejects_unknown_sorts()
    {
        var order = await ReceivedOrderAsync();
        var supplier = order.GetProperty("supplierId").GetGuid();
        var open = IdOf(await _desk.InvoicedAsync(IdOf(order), 50m));
        var settled = IdOf(await _desk.InvoicedAsync(IdOf(order), 25m));
        await StockDesk.Succeeded(await _desk.Buyer.PostAsync($"/api/v1/supplier-invoices/{settled}/pay", null), HttpStatusCode.OK);

        async Task<List<Guid>> ListAsync(string query) =>
            (await _desk.Buyer.GetFromJsonAsync<JsonElement>($"/api/v1/supplier-invoices?pageSize=100&supplierId={supplier}&purchaseOrderId={IdOf(order)}{query}"))
                .GetProperty("data").EnumerateArray().Select(IdOf).ToList();

        (await ListAsync("&status=Pending")).Should().Equal(open);
        (await ListAsync("&status=Paid")).Should().Equal(settled);
        (await ListAsync("&sort=-createdAt")).Should().Equal(settled, open);
        (await _desk.Buyer.GetAsync("/api/v1/supplier-invoices?sort=colour")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ═════════════════════════════════════════ Suppliers meet orders ═════════════════════════════════════════

    [Fact]
    public async Task A_supplier_we_are_still_waiting_on_cannot_be_deleted_but_can_be_deactivated_and_the_order_keeps_its_name()
    {
        var product = await _desk.NewProductAsync();
        var request = await _desk.NewRequestAsync(approve: true, new Want(product, 5));
        var supplier = await _desk.NewSupplierAsync();
        var order = await _desk.NewOrderAsync(request, supplier);

        var blocked = await _desk.Buyer.DeleteAsync($"/api/v1/suppliers/{supplier}");
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await OrderingDesk.CodeAsync(blocked)).Should().Be("SUPPLIER_HAS_OPEN_ORDERS");
        (await _desk.Buyer.PostAsync($"/api/v1/suppliers/{supplier}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _desk.Buyer.PostAsync($"/api/v1/suppliers/{supplier}/activate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Once everything arrived the order is no longer "open", and the supplier may go.
        await _desk.ReceivedAsync(IdOf(order), await _desk.NewWarehouseAsync(), new Arrived(OrderingDesk.LineOf(order, product), 5));
        (await _desk.Buyer.DeleteAsync($"/api/v1/suppliers/{supplier}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var after = await _desk.OrderAsync(IdOf(order));
        Str(after, "supplierName").Should().Be(Str(order, "supplierName"), "a soft-deleted supplier still has a name on its old orders");
    }
}