using FluentAssertions;
using Nexora.Application.Common.Messaging.Integration;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.UnitTests.Messaging;

/// <summary>The JSON a Week 7/8/10 consumer will receive. Changing a name here is a breaking change for every consumer, so it must fail a test first.</summary>
public class OrderingIntegrationEventTests
{
    private static readonly IntegrationEventCatalog Catalog = new(IntegrationEventDefinitions.All());

    private static readonly Guid Po = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Pr = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Supplier = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid User = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
    private static readonly Guid Warehouse = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
    private static readonly Guid Product = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
    private static readonly Guid Receipt = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Invoice = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void The_three_ordering_facts_are_published_under_module_aggregate_fact_names()
    {
        Catalog.RoutingKeys.Should().Contain(new[] { "purchasing.po.created", "purchasing.gr.received", "purchasing.invoice.recorded" });
    }

    [Fact]
    public void A_cancellation_stays_in_process()
    {
        Catalog.TryCreateDraft(new PurchaseOrderCancelled(Po, "PO-000001", User)).Should().BeNull();
    }

    [Fact]
    public void Purchase_order_created_payload()
    {
        var draft = Catalog.TryCreateDraft(new PurchaseOrderCreated(Po, "PO-000001", Pr, Supplier, 10m, 1, User, new DateOnly(2026, 11, 20)))!;

        draft.RoutingKey.Should().Be("purchasing.po.created");
        draft.PayloadJson.Should().Be("""{"purchaseOrderId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","poNumber":"PO-000001","purchaseRequestId":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb","supplierId":"cccccccc-cccc-cccc-cccc-cccccccccccc","totalAmount":10,"lineCount":1,"createdByUserId":"dddddddd-dddd-dddd-dddd-dddddddddddd","expectedDeliveryDate":"2026-11-20"}""");
    }

    [Fact]
    public void Goods_received_payload_carries_the_lines_and_the_fully_received_flag()
    {
        var at = new DateTime(2026, 11, 9, 10, 0, 0, DateTimeKind.Utc);
        var draft = Catalog.TryCreateDraft(new GoodsReceived(Receipt, "GR-000001", Po, "PO-000001", Warehouse, User, at, true, [new GoodsReceivedLine(Product, 5)]))!;

        draft.RoutingKey.Should().Be("purchasing.gr.received");
        draft.PayloadJson.Should().Be("""{"goodsReceiptId":"11111111-1111-1111-1111-111111111111","receiptNumber":"GR-000001","purchaseOrderId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","poNumber":"PO-000001","warehouseId":"eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee","receivedByUserId":"dddddddd-dddd-dddd-dddd-dddddddddddd","receivedAtUtc":"2026-11-09T10:00:00Z","purchaseOrderFullyReceived":true,"lines":[{"productId":"ffffffff-ffff-ffff-ffff-ffffffffffff","quantity":5}]}""");
    }

    [Fact]
    public void Supplier_invoice_recorded_payload_carries_the_received_value_for_the_anomaly_check()
    {
        var draft = Catalog.TryCreateDraft(new SupplierInvoiceRecorded(Invoice, "INV-1", Po, "PO-000001", Supplier, 11m, 1m, "USD", new DateOnly(2026, 11, 6), new DateOnly(2026, 12, 6), 4m, User))!;

        draft.RoutingKey.Should().Be("purchasing.invoice.recorded");
        draft.PayloadJson.Should().Be("""{"supplierInvoiceId":"22222222-2222-2222-2222-222222222222","invoiceNumber":"INV-1","purchaseOrderId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","poNumber":"PO-000001","supplierId":"cccccccc-cccc-cccc-cccc-cccccccccccc","amount":11,"taxAmount":1,"currencyCode":"USD","invoiceDate":"2026-11-06","dueDate":"2026-12-06","receivedValue":4,"recordedByUserId":"dddddddd-dddd-dddd-dddd-dddddddddddd"}""");
    }

    [Fact]
    public void A_missing_delivery_date_is_null_in_the_json_not_missing()
    {
        var draft = Catalog.TryCreateDraft(new PurchaseOrderCreated(Po, "PO-000001", Pr, Supplier, 10m, 1, User, null))!;

        draft.PayloadJson.Should().EndWith(""","expectedDeliveryDate":null}""");
    }
}
