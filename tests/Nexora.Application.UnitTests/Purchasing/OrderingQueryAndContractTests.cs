using FluentAssertions;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Purchasing.Commands;
using Nexora.Application.Purchasing.Queries;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.UnitTests.Purchasing;

public class OrderingQueryTests
{
    private readonly PurchasingWorld _w = new();

    [Fact]
    public async Task An_order_comes_back_with_its_supplier_and_product_names_from_one_batched_inventory_call()
    {
        var order = _w.ExistingOrder();
        var handler = new GetPurchaseOrderByIdQueryHandler(new FakeOrderQueries(_w.Db), _w.Products);

        var dto = await handler.Handle(new GetPurchaseOrderByIdQuery(order.Id), default);

        dto.SupplierName.Should().Be("Acme Trading");
        dto.Lines.Single().ProductSku.Should().StartWith("SKU-");
        dto.Lines.Single().ProductName.Should().StartWith("Name of SKU-");
        _w.Products.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_product_inventory_no_longer_knows_leaves_the_names_empty_instead_of_failing()
    {
        var order = _w.ExistingOrder();
        _w.Products.Products.Clear();

        var dto = await new GetPurchaseOrderByIdQueryHandler(new FakeOrderQueries(_w.Db), _w.Products).Handle(new GetPurchaseOrderByIdQuery(order.Id), default);

        dto.Lines.Single().ProductSku.Should().BeNull();
    }

    [Fact]
    public async Task An_unknown_order_receipt_or_invoice_is_a_404()
    {
        var order = () => new GetPurchaseOrderByIdQueryHandler(new FakeOrderQueries(_w.Db), _w.Products).Handle(new GetPurchaseOrderByIdQuery(Guid.NewGuid()), default);
        var receipt = () => new GetGoodsReceiptByIdQueryHandler(new FakeReceiptQueries(_w.Db), _w.Products).Handle(new GetGoodsReceiptByIdQuery(Guid.NewGuid()), default);
        var invoice = () => new GetSupplierInvoiceByIdQueryHandler(new FakeInvoiceQueries(_w.Db)).Handle(new GetSupplierInvoiceByIdQuery(Guid.NewGuid()), default);

        await order.Should().ThrowAsync<NotFoundException>();
        await receipt.Should().ThrowAsync<NotFoundException>();
        await invoice.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task A_receipt_comes_back_with_the_status_of_its_order_and_product_names()
    {
        var order = _w.ExistingOrder();
        var warehouse = _w.ExistingWarehouse();
        var receipt = order.Receive("GR-000050", warehouse.Id, _w.Receiver, _w.Clock.Now, [new GoodsReceiptLineInput(order.Lines[0].Id, 2)]);
        _w.Db.Receipts.Add(receipt);

        var dto = await new GetGoodsReceiptByIdQueryHandler(new FakeReceiptQueries(_w.Db), _w.Products).Handle(new GetGoodsReceiptByIdQuery(receipt.Id), default);

        dto.PurchaseOrderStatus.Should().Be("PartiallyReceived");
        dto.PoNumber.Should().Be(order.PoNumber);
        dto.Lines.Single().ProductName.Should().StartWith("Name of SKU-");
    }

    [Fact]
    public async Task An_invoice_comes_back_with_the_number_of_its_order()
    {
        var invoice = _w.ExistingInvoice();

        var dto = await new GetSupplierInvoiceByIdQueryHandler(new FakeInvoiceQueries(_w.Db)).Handle(new GetSupplierInvoiceByIdQuery(invoice.Id), default);

        dto.InvoiceNumber.Should().Be("INV-1");
        dto.PoNumber.Should().NotBeNull();
        dto.Lines.Should().ContainSingle();
    }
}

public class OrderingListValidatorTests
{
    // The whitelist is pinned EXACTLY: what is accepted must equal the list, so adding a sort (or dropping one) is a visible decision.
    private static readonly string?[] Candidates =
        [null, "createdAt", "-createdAt", "number", "-number", "receivedAt", "-receivedAt", "invoiceDate", "-invoiceDate", "dueDate", "-dueDate",
         "supplier", "amount", "warehouseId", "SupplierId; drop table"];

    [Fact]
    public void Purchase_order_sorts_are_a_whitelist()
    {
        var v = new ListPurchaseOrdersQueryValidator();

        var accepted = Candidates.Where(sort => v.Validate(new ListPurchaseOrdersQuery(new PageQuery(Sort: sort), null, null)).IsValid).ToArray();

        accepted.Should().Equal(new string?[] { null, "createdAt", "-createdAt", "number", "-number" });
    }

    [Fact]
    public void Goods_receipt_sorts_are_a_whitelist()
    {
        var v = new ListGoodsReceiptsQueryValidator();

        var accepted = Candidates.Where(sort => v.Validate(new ListGoodsReceiptsQuery(new PageQuery(Sort: sort), null)).IsValid).ToArray();

        accepted.Should().Equal(new string?[] { null, "number", "-number", "receivedAt", "-receivedAt" });
    }

    [Fact]
    public void Invoice_sorts_are_a_whitelist_and_search_is_limited()
    {
        var v = new ListSupplierInvoicesQueryValidator();

        var accepted = Candidates.Where(sort => v.Validate(new ListSupplierInvoicesQuery(new PageQuery(Sort: sort), null, null, null)).IsValid).ToArray();

        accepted.Should().Equal(new string?[] { null, "createdAt", "-createdAt", "invoiceDate", "-invoiceDate", "dueDate", "-dueDate" });
        v.Validate(new ListSupplierInvoicesQuery(new PageQuery(Search: new string('x', 101)), null, null, null)).IsValid.Should().BeFalse();
    }
}

/// <summary>The rules that live in attributes: who may call, what is audited, and what is retried.</summary>
public class OrderingContractTests
{
    private static string Permission<T>() => typeof(T).GetCustomAttributes(typeof(RequiresPermissionAttribute), false).Cast<RequiresPermissionAttribute>().Single().Permission;
    private static string? Audited<T>() => typeof(T).GetCustomAttributes(typeof(AuditableAttribute), false).Cast<AuditableAttribute>().SingleOrDefault()?.Action;
    private static bool Retried<T>() => typeof(T).GetCustomAttributes(typeof(RetryOnConcurrencyAttribute), false).Length > 0;

    [Fact]
    public void Ordering_cancelling_and_reading_orders_use_the_po_permissions()
    {
        Permission<CreatePurchaseOrderCommand>().Should().Be(P.Purchasing.PoCreate);
        Permission<CancelPurchaseOrderCommand>().Should().Be(P.Purchasing.PoCreate);
        Permission<GetPurchaseOrderByIdQuery>().Should().Be(P.Purchasing.PoRead);
        Permission<ListPurchaseOrdersQuery>().Should().Be(P.Purchasing.PoRead);
    }

    [Fact]
    public void Only_gr_create_records_a_receipt_and_gr_read_reads_them()
    {
        Permission<RecordGoodsReceiptCommand>().Should().Be(P.Purchasing.GrCreate);
        Permission<GetGoodsReceiptByIdQuery>().Should().Be(P.Purchasing.GrRead);
        Permission<ListGoodsReceiptsQuery>().Should().Be(P.Purchasing.GrRead);
    }

    [Fact]
    public void Recording_paying_and_disputing_an_invoice_use_the_invoice_permissions()
    {
        Permission<RecordSupplierInvoiceCommand>().Should().Be(P.Purchasing.InvoiceCreate);
        Permission<MarkSupplierInvoicePaidCommand>().Should().Be(P.Purchasing.InvoiceCreate);
        Permission<DisputeSupplierInvoiceCommand>().Should().Be(P.Purchasing.InvoiceCreate);
        Permission<GetSupplierInvoiceByIdQuery>().Should().Be(P.Purchasing.InvoiceRead);
        Permission<ListSupplierInvoicesQuery>().Should().Be(P.Purchasing.InvoiceRead);
    }

    [Fact]
    public void Every_state_change_is_audited_under_a_name_of_its_own()
    {
        Audited<CreatePurchaseOrderCommand>().Should().Be("PurchaseOrder.Created");
        Audited<CancelPurchaseOrderCommand>().Should().Be("PurchaseOrder.Cancelled");
        Audited<RecordGoodsReceiptCommand>().Should().Be("GoodsReceipt.Recorded");
        Audited<RecordSupplierInvoiceCommand>().Should().Be("SupplierInvoice.Recorded");
        Audited<MarkSupplierInvoicePaidCommand>().Should().Be("SupplierInvoice.Paid");
        Audited<DisputeSupplierInvoiceCommand>().Should().Be("SupplierInvoice.Disputed");
    }

    [Fact]
    public void Only_the_goods_receipt_is_retried_on_a_concurrency_conflict()
    {
        Retried<RecordGoodsReceiptCommand>().Should().BeTrue();
        Retried<CreatePurchaseOrderCommand>().Should().BeFalse();
        Retried<CancelPurchaseOrderCommand>().Should().BeFalse();
        Retried<RecordSupplierInvoiceCommand>().Should().BeFalse();
        Retried<MarkSupplierInvoicePaidCommand>().Should().BeFalse();
    }
}

public class CreatePurchaseOrderValidatorTests
{
    private static CreatePurchaseOrderCommand Valid() => new(Guid.NewGuid(), Guid.NewGuid(), null, []);
    private static IReadOnlyList<string> Fields(FluentValidation.Results.ValidationResult r) => r.Errors.Select(e => e.PropertyName).Distinct().ToList();
    private static FluentValidation.Results.ValidationResult Check(CreatePurchaseOrderCommand c) => new CreatePurchaseOrderCommandValidator().Validate(c);

    [Fact]
    public void A_command_without_terms_is_valid() => Check(Valid()).IsValid.Should().BeTrue();

    [Fact]
    public void Both_ids_are_required() =>
        Fields(Check(new CreatePurchaseOrderCommand(Guid.Empty, Guid.Empty, null, []))).Should().BeEquivalentTo(new[] { "PurchaseRequestId", "SupplierId" });

    [Fact]
    public void A_price_in_the_terms_is_not_negative_and_has_at_most_four_decimals()
    {
        Fields(Check(Valid() with { Lines = [new PurchaseOrderLineTerms(Guid.NewGuid(), -1m)] })).Should().Equal("Lines[0].UnitPrice");
        Fields(Check(Valid() with { Lines = [new PurchaseOrderLineTerms(Guid.NewGuid(), 1.00001m)] })).Should().Equal("Lines[0].UnitPrice");
        Check(Valid() with { Lines = [new PurchaseOrderLineTerms(Guid.NewGuid(), 1.2345m)] }).IsValid.Should().BeTrue();
        Check(Valid() with { Lines = [new PurchaseOrderLineTerms(Guid.NewGuid(), null, true)] }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void An_order_has_at_most_as_many_lines_as_a_request()
    {
        var terms = Enumerable.Range(0, PurchaseOrder.MaxLines + 1).Select(_ => new PurchaseOrderLineTerms(Guid.NewGuid(), 1m)).ToList();

        Check(Valid() with { Lines = terms }).IsValid.Should().BeFalse();
    }
}