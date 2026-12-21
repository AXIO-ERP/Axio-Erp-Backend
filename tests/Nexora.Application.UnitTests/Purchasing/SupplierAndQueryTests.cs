using FluentAssertions;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Purchasing.Commands;
using Nexora.Application.Purchasing.Queries;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;

namespace Nexora.Application.UnitTests.Purchasing;

public class SupplierCommandTests
{
    private readonly PurchasingWorld _w = new();

    private Supplier Existing(string name = "Delta Parts")
    {
        var s = Supplier.Create(name, "a@delta.example", null, _w.Clock.Now, _w.Manager);
        _w.Db.Suppliers.Add(s);
        return s;
    }

    [Fact]
    public async Task A_supplier_is_created_by_the_caller()
    {
        var handler = new CreateSupplierCommandHandler(_w.Suppliers, _w.Db, _w.As(_w.Manager), _w.Clock);

        var dto = await handler.Handle(new CreateSupplierCommand(" Delta Parts ", "Orders@Delta.example", "123"), default);

        dto.Name.Should().Be("Delta Parts");
        dto.Email.Should().Be("orders@delta.example");
        dto.IsActive.Should().BeTrue();
        dto.CreatedAtUtc.Should().Be(_w.Clock.Now);
        _w.Db.Suppliers.Single().CreatedByUserId.Should().Be(_w.Manager);
    }

    [Fact]
    public async Task A_bad_e_mail_is_a_422_from_the_aggregate()
    {
        var handler = new CreateSupplierCommandHandler(_w.Suppliers, _w.Db, _w.As(_w.Manager), _w.Clock);

        var act = () => handler.Handle(new CreateSupplierCommand("Delta", "nope", null), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("SUPPLIER_EMAIL_INVALID");
    }

    [Fact]
    public async Task Update_changes_the_details()
    {
        var supplier = Existing();

        var dto = await new UpdateSupplierCommandHandler(_w.Suppliers, _w.Db).Handle(new UpdateSupplierCommand(supplier.Id, "Delta Ltd", null, "999"), default);

        dto.Name.Should().Be("Delta Ltd");
        dto.Phone.Should().Be("999");
    }

    [Fact]
    public async Task Deactivate_then_activate_flips_the_flag()
    {
        var supplier = Existing();

        await new DeactivateSupplierCommandHandler(_w.Suppliers, _w.Db).Handle(new DeactivateSupplierCommand(supplier.Id), default);
        supplier.IsActive.Should().BeFalse();

        await new ActivateSupplierCommandHandler(_w.Suppliers, _w.Db).Handle(new ActivateSupplierCommand(supplier.Id), default);
        supplier.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task A_deleted_supplier_becomes_a_404_for_everything_after()
    {
        var supplier = Existing();

        await new DeleteSupplierCommandHandler(_w.Suppliers, _w.Orders, _w.Db)
            .Handle(new DeleteSupplierCommand(supplier.Id), default);


        await FluentActions.Invoking(() => new UpdateSupplierCommandHandler(_w.Suppliers, _w.Db).Handle(new UpdateSupplierCommand(supplier.Id, "X", null, null), default))
            .Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task An_unknown_supplier_is_a_404()
    {
        var act = () => new DeactivateSupplierCommandHandler(_w.Suppliers, _w.Db).Handle(new DeactivateSupplierCommand(Guid.NewGuid()), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}

public class PurchaseRequestQueryTests
{
    private readonly PurchasingWorld _w = new();

    private GetPurchaseRequestByIdQueryHandler Handler(Guid? user) => new(new FakeRequestQueries(_w.Db), _w.Products, _w.As(user));

    [Fact]
    public async Task Product_sku_and_name_are_filled_in_through_the_inventory_contract_in_one_batched_call()
    {
        var pr = _w.Existing();

        var dto = await Handler(_w.Manager).Handle(new GetPurchaseRequestByIdQuery(pr.Id), default);

        var line = dto.Lines.Should().ContainSingle().Which;
        line.ProductSku.Should().Be("SKU-1");
        line.ProductName.Should().Be("Name of SKU-1");
        _w.Products.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_product_inventory_no_longer_knows_leaves_the_names_empty_instead_of_failing()
    {
        var pr = _w.Existing();
        _w.Products.Products.Clear();

        var dto = await Handler(_w.Manager).Handle(new GetPurchaseRequestByIdQuery(pr.Id), default);

        dto.Lines.Single().ProductSku.Should().BeNull();
    }

    [Fact]
    public async Task Someone_elses_draft_is_a_404()
    {
        var draft = _w.Existing(PurchaseRequestStatus.Draft);

        await FluentActions.Invoking(() => Handler(_w.Manager).Handle(new GetPurchaseRequestByIdQuery(draft.Id), default)).Should().ThrowAsync<NotFoundException>();
        (await Handler(_w.Requester).Handle(new GetPurchaseRequestByIdQuery(draft.Id), default)).Status.Should().Be("Draft");
    }
}