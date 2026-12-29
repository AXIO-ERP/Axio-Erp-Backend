using FluentAssertions;

using FluentValidation;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Purchasing.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.UnitTests.Purchasing;

public class CreatePurchaseOrderTests
{
    private readonly PurchasingWorld _w = new();

    private CreatePurchaseOrderCommandHandler Handler(Guid? user = null) =>
        new(_w.Requests, _w.Suppliers, _w.Orders, _w.DocumentNumbers, _w.Products, _w.Db, _w.Audit, _w.As(user ?? _w.Clerk), _w.Clock);

    private static CreatePurchaseOrderCommand Command(PurchaseRequest request, Supplier supplier, DateOnly? delivery = null, params PurchaseOrderLineTerms[] terms) =>
        new(request.Id, supplier.Id, delivery, terms);

    [Fact]
    public async Task An_approved_request_becomes_an_issued_order_with_the_next_number()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);
        var supplier = _w.ExistingSupplier();

        var dto = await Handler().Handle(Command(request, supplier), default);

        dto.PoNumber.Should().Be("PO-000001");
        dto.Status.Should().Be("Issued");
        dto.SupplierName.Should().Be("Acme Trading");
        dto.PurchaseRequestId.Should().Be(request.Id);
        dto.OrderDate.Should().Be(new DateOnly(2026, 11, 6));
        dto.CurrencyCode.Should().Be("USD");
        dto.CreatedByUserId.Should().Be(_w.Clerk);
        _w.Db.Orders.Should().ContainSingle();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task The_lines_are_copied_from_the_request_and_priced_at_its_estimate()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);

        var dto = await Handler().Handle(Command(request, _w.ExistingSupplier()), default);

        var line = dto.Lines.Should().ContainSingle().Which;
        line.ProductId.Should().Be(request.Lines[0].ProductId);
        line.QuantityOrdered.Should().Be(5);
        line.QuantityReceived.Should().Be(0);
        line.UnitPrice.Should().Be(2m);
        line.AllowOverReceipt.Should().BeFalse();
        dto.TotalAmount.Should().Be(10m);
    }

    [Fact]
    public async Task Terms_can_change_the_price_and_allow_over_receipt_for_one_product()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);
        var terms = new PurchaseOrderLineTerms(request.Lines[0].ProductId, 3.5m, AllowOverReceipt: true);

        var dto = await Handler().Handle(Command(request, _w.ExistingSupplier(), null, terms), default);

        dto.Lines.Single().UnitPrice.Should().Be(3.5m);
        dto.Lines.Single().AllowOverReceipt.Should().BeTrue();
        dto.TotalAmount.Should().Be(17.5m);
    }

    [Fact]
    public async Task The_expected_delivery_date_is_kept_when_it_is_not_before_the_order_date()
    {
        var dto = await Handler().Handle(Command(_w.Existing(PurchaseRequestStatus.Approved), _w.ExistingSupplier(), new DateOnly(2026, 11, 20)), default);

        dto.ExpectedDeliveryDate.Should().Be(new DateOnly(2026, 11, 20));
    }

    [Fact]
    public async Task Creating_an_order_says_so_to_the_outside_world_once()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);

        await Handler().Handle(Command(request, _w.ExistingSupplier()), default);

        var created = _w.Db.Orders.Single().DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseOrderCreated>().Which;
        created.PurchaseRequestId.Should().Be(request.Id);
        created.TotalAmount.Should().Be(10m);
        created.LineCount.Should().Be(1);
    }

    [Fact]
    public async Task The_lines_get_an_explicit_audit_row_because_children_are_not_audited_by_themselves()
    {
        await Handler().Handle(Command(_w.Existing(PurchaseRequestStatus.Approved), _w.ExistingSupplier()), default);

        var row = _w.Audit.Explicit.Should().ContainSingle().Which;
        row.EntityType.Should().Be("PurchaseOrderLines");
        row.ActorId.Should().Be(_w.Clerk);
    }

    [Theory]
    [InlineData(PurchaseRequestStatus.Draft)]
    [InlineData(PurchaseRequestStatus.PendingApproval)]
    [InlineData(PurchaseRequestStatus.Rejected)]
    public async Task A_request_that_is_not_approved_cannot_be_ordered(PurchaseRequestStatus status)
    {
        // A draft belongs to its owner, so the clerk must be the owner for this case to reach the status rule rather than the "does not exist" rule.
        var request = _w.Existing(status, owner: status == PurchaseRequestStatus.Draft ? _w.Clerk : null);

        var act = () => Handler().Handle(Command(request, _w.ExistingSupplier()), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PO_REQUEST_NOT_APPROVED");
        _w.Db.Orders.Should().BeEmpty();
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task Someone_elses_draft_does_not_exist_for_the_caller()
    {
        var draft = _w.Existing(PurchaseRequestStatus.Draft);

        var act = () => Handler().Handle(Command(draft, _w.ExistingSupplier()), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("PurchaseRequestId");
    }

    [Fact]
    public async Task An_unknown_request_or_supplier_is_a_400_naming_the_field()
    {
        var act1 = () => Handler().Handle(new CreatePurchaseOrderCommand(Guid.NewGuid(), _w.ExistingSupplier().Id, null, []), default);
        var act2 = () => Handler().Handle(new CreatePurchaseOrderCommand(_w.Existing(PurchaseRequestStatus.Approved).Id, Guid.NewGuid(), null, []), default);

        (await act1.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("PurchaseRequestId");
        (await act2.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("SupplierId");
    }

    [Fact]
    public async Task A_deleted_supplier_is_a_400_like_an_unknown_one()
    {
        var supplier = _w.ExistingSupplier();
        supplier.Delete();

        var act = () => Handler().Handle(Command(_w.Existing(PurchaseRequestStatus.Approved), supplier), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("SupplierId");
    }

    [Fact]
    public async Task An_inactive_supplier_cannot_receive_orders()
    {
        var act = () => Handler().Handle(Command(_w.Existing(PurchaseRequestStatus.Approved), _w.ExistingSupplier(active: false)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("SUPPLIER_INACTIVE");
    }

    [Fact]
    public async Task One_request_cannot_be_ordered_twice()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);
        var supplier = _w.ExistingSupplier();
        await Handler().Handle(Command(request, supplier), default);

        var act = () => Handler().Handle(Command(request, supplier), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PR_ALREADY_ORDERED");
        _w.Db.Orders.Should().ContainSingle();
    }

    [Fact]
    public async Task A_discontinued_product_cannot_be_ordered()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);
        _w.Products.Products[request.Lines[0].ProductId] = _w.Products.Products[request.Lines[0].ProductId] with { IsActive = false };

        var act = () => Handler().Handle(Command(request, _w.ExistingSupplier()), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PRODUCT_INACTIVE");
    }

    [Fact]
    public async Task Terms_for_a_product_that_is_not_on_the_request_are_a_400_naming_the_line()
    {
        var request = _w.Existing(PurchaseRequestStatus.Approved);
        var terms = new PurchaseOrderLineTerms(Guid.NewGuid(), 1m);

        var act = () => Handler().Handle(Command(request, _w.ExistingSupplier(), null, terms), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("Lines[0].ProductId");
    }

    [Fact]
    public async Task A_delivery_date_before_the_order_date_is_a_422()
    {
        var act = () => Handler().Handle(Command(_w.Existing(PurchaseRequestStatus.Approved), _w.ExistingSupplier(), new DateOnly(2026, 11, 5)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PO_DELIVERY_BEFORE_ORDER");
    }

    [Fact]
    public async Task Without_a_caller_nothing_happens()
    {
        var handler = new CreatePurchaseOrderCommandHandler(_w.Requests, _w.Suppliers, _w.Orders, _w.DocumentNumbers, _w.Products, _w.Db, _w.Audit, _w.As(null), _w.Clock);

        var act = () => handler.Handle(Command(_w.Existing(PurchaseRequestStatus.Approved), _w.ExistingSupplier()), default);

        await act.Should().ThrowAsync<UnauthorizedException>();
        _w.Db.Orders.Should().BeEmpty();
    }
}

public class CancelPurchaseOrderTests
{
    private readonly PurchasingWorld _w = new();

    private CancelPurchaseOrderCommandHandler Handler() => new(_w.Orders, _w.Suppliers, _w.Products, _w.Db, _w.As(_w.Clerk), _w.Clock);

    [Fact]
    public async Task An_order_that_received_nothing_can_be_cancelled()
    {
        var order = _w.ExistingOrder();

        var dto = await Handler().Handle(new CancelPurchaseOrderCommand(order.Id), default);

        dto.Status.Should().Be("Cancelled");
        dto.SupplierName.Should().Be("Acme Trading");
        order.Status.Should().Be(PurchaseOrderStatus.Cancelled);
        order.ModifiedByUserId.Should().Be(_w.Clerk);
        order.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<PurchaseOrderCancelled>();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task An_order_that_already_received_goods_cannot_be_cancelled()
    {
        var order = _w.ExistingOrderReceived(2);

        var act = () => Handler().Handle(new CancelPurchaseOrderCommand(order.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PO_NOT_CANCELLABLE");
        order.Status.Should().Be(PurchaseOrderStatus.PartiallyReceived);
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task Cancelling_twice_is_a_422_the_second_time()
    {
        var order = _w.ExistingOrder();
        await Handler().Handle(new CancelPurchaseOrderCommand(order.Id), default);

        var act = () => Handler().Handle(new CancelPurchaseOrderCommand(order.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PO_NOT_CANCELLABLE");
    }

    [Fact]
    public async Task An_unknown_order_is_a_404()
    {
        var act = () => Handler().Handle(new CancelPurchaseOrderCommand(Guid.NewGuid()), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}

public class DeleteSupplierGuardTests
{
    private readonly PurchasingWorld _w = new();

    private DeleteSupplierCommandHandler Handler() => new(_w.Suppliers, _w.Orders, _w.Db);

    [Fact]
    public async Task A_supplier_with_an_issued_order_cannot_be_deleted()
    {
        var supplier = _w.ExistingSupplier();
        _w.ExistingOrder(supplier);

        var act = () => Handler().Handle(new DeleteSupplierCommand(supplier.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("SUPPLIER_HAS_OPEN_ORDERS");
        supplier.IsDeleted.Should().BeFalse();
        _w.Db.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task A_supplier_with_a_partially_received_order_cannot_be_deleted()
    {
        var supplier = _w.ExistingSupplier();
        var order = _w.ExistingOrder(supplier);
        order.Receive("GR-900002", _w.ExistingWarehouse("W2").Id, _w.Clerk, _w.Clock.Now, [new GoodsReceiptLineInput(order.Lines[0].Id, 2)]);

        var act = () => Handler().Handle(new DeleteSupplierCommand(supplier.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("SUPPLIER_HAS_OPEN_ORDERS");
        supplier.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task A_supplier_whose_orders_are_all_finished_can_be_deleted()
    {
        var supplier = _w.ExistingSupplier();
        var order = _w.ExistingOrder(supplier);
        order.Cancel(_w.Clerk, _w.Clock.Now);

        await Handler().Handle(new DeleteSupplierCommand(supplier.Id), default);

        supplier.IsDeleted.Should().BeTrue();
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task A_supplier_with_a_fully_received_order_can_be_deleted()
    {
        var supplier = _w.ExistingSupplier();
        var order = _w.ExistingOrder(supplier);
        order.Receive("GR-900003", _w.ExistingWarehouse("W3").Id, _w.Clerk, _w.Clock.Now, [new GoodsReceiptLineInput(order.Lines[0].Id, 5)]);

        await Handler().Handle(new DeleteSupplierCommand(supplier.Id), default);

        supplier.IsDeleted.Should().BeTrue();
    }

    [Fact]
    public async Task Another_suppliers_open_order_does_not_block_the_delete()
    {
        var supplier = _w.ExistingSupplier("Delta");
        _w.ExistingOrder(_w.ExistingSupplier("Other"));

        await Handler().Handle(new DeleteSupplierCommand(supplier.Id), default);

        supplier.IsDeleted.Should().BeTrue();
    }
}