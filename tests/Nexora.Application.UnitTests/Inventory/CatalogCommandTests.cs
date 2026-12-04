using FluentAssertions;

using FluentValidation;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory;
using Nexora.Application.Inventory.Commands;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Application.UnitTests.Inventory;

public class CategoryCommandTests
{
    private readonly InventoryWorld _w = new();

    private CreateCategoryCommandHandler Create() => new(_w.Categories, _w.Db);
    private UpdateCategoryCommandHandler Update() => new(_w.Categories, _w.Db);
    private DeleteCategoryCommandHandler Delete() => new(_w.Categories, _w.Db);

    [Fact]
    public async Task A_category_gets_its_id_when_it_is_saved()
    {
        var dto = await Create().Handle(new CreateCategoryCommand("  Electronics ", null), default);

        dto.Id.Should().BeGreaterThan(0);
        dto.Name.Should().Be("Electronics");
        _w.Db.Categories.Should().HaveCount(1);
    }

    [Fact]
    public async Task Two_categories_cannot_share_a_name()
    {
        _w.AddCategory("Electronics");

        var act = () => Create().Handle(new CreateCategoryCommand("electronics", null), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("CATEGORY_NAME_EXISTS");
    }

    [Fact]
    public async Task A_parent_that_does_not_exist_is_a_400_on_parentCategoryId()
    {
        var act = () => Create().Handle(new CreateCategoryCommand("Phones", 999), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("ParentCategoryId");
    }

    [Fact]
    public async Task Renaming_to_its_own_name_is_not_a_duplicate()
    {
        var electronics = _w.AddCategory("Electronics");

        var dto = await Update().Handle(new UpdateCategoryCommand(electronics.Id, "Electronics", null), default);

        dto.Name.Should().Be("Electronics");
    }

    [Fact]
    public async Task A_category_cannot_be_moved_under_its_own_descendant()
    {
        var root = _w.AddCategory("Root");
        var child = _w.AddCategory("Child", root.Id);
        var grandchild = _w.AddCategory("Grandchild", child.Id);

        var act = () => Update().Handle(new UpdateCategoryCommand(root.Id, "Root", grandchild.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("CATEGORY_CYCLE");
    }

    [Fact]
    public async Task A_category_can_be_moved_to_the_top_level()
    {
        var root = _w.AddCategory("Root");
        var child = _w.AddCategory("Child", root.Id);

        var dto = await Update().Handle(new UpdateCategoryCommand(child.Id, "Child", null), default);

        dto.ParentCategoryId.Should().BeNull();
    }

    [Fact]
    public async Task A_missing_category_is_a_404()
    {
        var act = () => Update().Handle(new UpdateCategoryCommand(12345, "X", null), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task A_category_with_sub_categories_cannot_be_deleted()
    {
        var root = _w.AddCategory("Root");
        _w.AddCategory("Child", root.Id);

        var act = () => Delete().Handle(new DeleteCategoryCommand(root.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("CATEGORY_HAS_CHILDREN");
    }

    [Fact]
    public async Task A_category_that_products_use_cannot_be_deleted()
    {
        var category = _w.AddCategory("Used");
        _w.AddProduct("SKU-USED", categoryId: category.Id);

        var act = () => Delete().Handle(new DeleteCategoryCommand(category.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("CATEGORY_IN_USE");
    }

    [Fact]
    public async Task An_unused_leaf_category_can_be_deleted()
    {
        var category = _w.AddCategory("Lonely");

        await Delete().Handle(new DeleteCategoryCommand(category.Id), default);

        _w.Db.Categories.Should().NotContain(category);
    }
}

public class ProductCommandTests
{
    private readonly InventoryWorld _w = new();
    private readonly Category _category;

    public ProductCommandTests() => _category = _w.AddCategory("General");

    private CreateProductCommandHandler Create() => new(_w.Products, _w.Categories, _w.Db, _w.User, _w.Clock);
    private UpdateProductCommandHandler Update() => new(_w.Products, _w.Categories, _w.Db, _w.User, _w.Clock);

    private CreateProductCommand NewProduct(string sku = "ab-100", string? barcode = null, int? categoryId = null) =>
        new(sku, "Cordless drill", categoryId ?? _category.Id, barcode, 129.90m, 80m, 5, false, false);

    [Fact]
    public async Task A_new_product_is_created_active_in_usd_with_a_normalised_sku_and_the_creator_recorded()
    {
        var dto = await Create().Handle(NewProduct(barcode: "5901234123457"), default);

        dto.Sku.Should().Be("AB-100");
        dto.CurrencyCode.Should().Be("USD");
        dto.IsActive.Should().BeTrue();
        dto.UnitPrice.Should().Be(129.90m);
        _w.Db.Products.Should().HaveCount(1);
        _w.Db.Products[0].CreatedByUserId.Should().Be(InventoryWorld.Caller);
    }

    [Fact]
    public async Task The_sku_is_unique_whatever_its_letter_case()
    {
        await Create().Handle(NewProduct("ab-100"), default);

        var act = () => Create().Handle(NewProduct("AB-100"), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PRODUCT_SKU_EXISTS");
    }

    [Fact]
    public async Task A_barcode_identifies_one_product_only()
    {
        await Create().Handle(NewProduct("A-1", "5901234123457"), default);

        var act = () => Create().Handle(NewProduct("A-2", "5901234123457"), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PRODUCT_BARCODE_EXISTS");
    }

    [Fact]
    public async Task A_category_that_does_not_exist_is_a_400_on_categoryId()
    {
        var act = () => Create().Handle(NewProduct(categoryId: 999_999), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("CategoryId");
    }

    [Fact]
    public async Task A_negative_price_that_slips_past_validation_is_still_refused_by_the_domain()
    {
        var act = () => Create().Handle(NewProduct() with { UnitPrice = -1m }, default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("MONEY_NEGATIVE");
    }

    [Fact]
    public async Task An_update_replaces_the_editable_fields_but_never_the_sku_or_the_tracking_flags()
    {
        var product = _w.AddProduct("KEEP-ME", batches: true, categoryId: _category.Id);

        var dto = await Update().Handle(new UpdateProductCommand(product.Id, "Renamed", _category.Id, null, 15m, 9m, 3), default);

        dto.Name.Should().Be("Renamed");
        dto.UnitPrice.Should().Be(15m);
        dto.MinStockLevel.Should().Be(3);
        dto.Sku.Should().Be("KEEP-ME");
        dto.TracksBatches.Should().BeTrue();
        _w.Db.Products[0].ModifiedByUserId.Should().Be(InventoryWorld.Caller);
    }

    [Fact]
    public async Task A_product_may_keep_its_own_barcode_but_not_take_anothers()
    {
        var mine = _w.AddProduct("MINE", barcode: "111111");
        _w.AddProduct("THEIRS", barcode: "222222");

        await Update().Handle(new UpdateProductCommand(mine.Id, "Mine", mine.CategoryId, "111111", 1m, 1m, 0), default);

        var act = () => Update().Handle(new UpdateProductCommand(mine.Id, "Mine", mine.CategoryId, "222222", 1m, 1m, 0), default);
        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PRODUCT_BARCODE_EXISTS");
    }

    [Fact]
    public async Task Deactivate_and_activate_flip_the_flag_and_refuse_a_repeat()
    {
        var product = _w.AddProduct();

        var off = await new DeactivateProductCommandHandler(_w.Products, _w.Db, _w.User, _w.Clock).Handle(new DeactivateProductCommand(product.Id), default);
        off.IsActive.Should().BeFalse();

        var again = () => new DeactivateProductCommandHandler(_w.Products, _w.Db, _w.User, _w.Clock).Handle(new DeactivateProductCommand(product.Id), default);
        (await again.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PRODUCT_ALREADY_INACTIVE");

        var on = await new ActivateProductCommandHandler(_w.Products, _w.Db, _w.User, _w.Clock).Handle(new ActivateProductCommand(product.Id), default);
        on.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task A_product_with_stock_on_hand_cannot_be_deleted()
    {
        var product = _w.AddProduct();
        _w.Shelve(product, _w.AddWarehouse(), 4);

        var act = () => new DeleteProductCommandHandler(_w.Products, _w.StockItems, _w.Db, _w.User, _w.Clock).Handle(new DeleteProductCommand(product.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("PRODUCT_HAS_STOCK");
    }

    [Fact]
    public async Task Deleting_a_product_hides_it_and_frees_its_sku_for_reuse()
    {
        await Create().Handle(NewProduct("REUSE-ME"), default);
        var id = _w.Db.Products[0].Id;

        await new DeleteProductCommandHandler(_w.Products, _w.StockItems, _w.Db, _w.User, _w.Clock).Handle(new DeleteProductCommand(id), default);

        (await _w.Products.GetByIdAsync(id, default)).Should().BeNull("a soft-deleted product is invisible");
        var again = await Create().Handle(NewProduct("REUSE-ME"), default);
        again.Id.Should().NotBe(id);
    }
}

public class BatchAndSerialCommandTests
{
    private readonly InventoryWorld _w = new();

    private CreateBatchCommandHandler CreateBatch() => new(_w.Products, _w.Batches, _w.Db, _w.Clock);
    private RegisterSerialsCommandHandler Register() => new(_w.Products, _w.Serials, _w.Audit, _w.Db, _w.User);

    public BatchAndSerialCommandTests() => _w.Audit.Begin("SerialNumbers.Registered");

    [Fact]
    public async Task A_batch_defaults_its_received_date_to_today()
    {
        var milk = _w.AddProduct("MILK", batches: true);

        var dto = await CreateBatch().Handle(new CreateBatchCommand(milk.Id, " L-2026-03 ", new DateOnly(2026, 3, 20), null), default);

        dto.BatchNumber.Should().Be("L-2026-03");
        dto.ReceivedDate.Should().Be(new DateOnly(2026, 3, 1));
        dto.ExpirationDate.Should().Be(new DateOnly(2026, 3, 20));
    }

    [Fact]
    public async Task A_product_that_does_not_track_batches_cannot_have_one()
    {
        var plain = _w.AddProduct("PLAIN");

        var act = () => CreateBatch().Handle(new CreateBatchCommand(plain.Id, "B-1", null, null), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PRODUCT_NOT_BATCH_TRACKED");
    }

    [Fact]
    public async Task A_batch_number_is_unique_per_product()
    {
        var milk = _w.AddProduct("MILK", batches: true);
        var cheese = _w.AddProduct("CHEESE", batches: true);
        await CreateBatch().Handle(new CreateBatchCommand(milk.Id, "B-1", null, null), default);

        await CreateBatch().Handle(new CreateBatchCommand(cheese.Id, "B-1", null, null), default);      // another product: fine
        var act = () => CreateBatch().Handle(new CreateBatchCommand(milk.Id, "B-1", null, null), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("BATCH_NUMBER_EXISTS");
    }

    [Fact]
    public async Task A_batch_number_is_compared_after_normalisation_so_letter_case_cannot_dodge_the_check()
    {
        var milk = _w.AddProduct("MILK", batches: true);
        await CreateBatch().Handle(new CreateBatchCommand(milk.Id, "lot-7", null, null), default);

        var act = () => CreateBatch().Handle(new CreateBatchCommand(milk.Id, " LOT-7 ", null, null), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("BATCH_NUMBER_EXISTS");
    }

    [Fact]
    public async Task A_batch_that_expires_before_it_was_received_is_refused()
    {
        var milk = _w.AddProduct("MILK", batches: true);

        var act = () => CreateBatch().Handle(new CreateBatchCommand(milk.Id, "B-9", new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("BATCH_EXPIRY_BEFORE_RECEIPT");
    }

    [Fact]
    public async Task Serials_are_registered_in_bulk_normalised_and_audited_as_one_row()
    {
        var phone = _w.AddProduct("PHONE", serials: true);

        var dtos = await Register().Handle(new RegisterSerialsCommand(phone.Id, ["sn-001", " SN-002 ", "sn-003"]), default);

        dtos.Select(d => d.SerialValue).Should().Equal("SN-001", "SN-002", "SN-003");
        dtos.Should().OnlyContain(d => d.Status == "InStock");
        _w.Db.Serials.Should().HaveCount(3);
        _w.Audit.Explicit.Should().ContainSingle(r => r.EntityType == "Product" && r.EntityId == phone.Id.ToString());
        _w.Db.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task A_serial_repeated_inside_one_request_is_a_400_that_points_at_the_repeat()
    {
        var phone = _w.AddProduct("PHONE", serials: true);

        var act = () => Register().Handle(new RegisterSerialsCommand(phone.Id, ["SN-1", "SN-2", "sn-1"]), default);

        (await act.Should().ThrowAsync<ValidationException>()).Which.Errors.Select(e => e.PropertyName).Should().Equal("SerialValues[2]");
        _w.Db.Serials.Should().BeEmpty();
    }

    [Fact]
    public async Task A_serial_that_is_already_registered_is_a_409_listing_each_offender()
    {
        var phone = _w.AddProduct("PHONE", serials: true);
        _w.AddSerial(phone, "SN-2");

        var act = () => Register().Handle(new RegisterSerialsCommand(phone.Id, ["SN-1", "SN-2", "SN-3"]), default);

        var ex = (await act.Should().ThrowAsync<ConflictException>()).Which;
        ex.Code.Should().Be("SERIAL_NUMBER_EXISTS");
        ex.Details!.Select(d => d.Field).Should().Equal("serialValues[1]");
        _w.Db.Serials.Should().HaveCount(1, "nothing from the request was added");
    }

    [Fact]
    public async Task A_product_that_does_not_track_serials_cannot_have_them()
    {
        var plain = _w.AddProduct("PLAIN");

        var act = () => Register().Handle(new RegisterSerialsCommand(plain.Id, ["SN-1"]), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("PRODUCT_NOT_SERIAL_TRACKED");
    }
}

public class DeactivateWarehouseHandlerTests
{
    private readonly InventoryWorld _w = new();

    private DeactivateWarehouseCommandHandler Sut() => new(_w.Warehouses, _w.StockItems, _w.Db);

    [Fact]
    public async Task A_warehouse_without_stock_can_be_closed()
    {
        var warehouse = _w.AddWarehouse();

        var dto = await Sut().Handle(new DeactivateWarehouseCommand(warehouse.Id), default);

        dto.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task A_warehouse_that_still_holds_stock_cannot_be_closed()
    {
        var warehouse = _w.AddWarehouse();
        _w.Shelve(_w.AddProduct(), warehouse, 1);

        var act = () => Sut().Handle(new DeactivateWarehouseCommand(warehouse.Id), default);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("WAREHOUSE_HAS_STOCK");
        warehouse.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task Closing_a_closed_warehouse_is_a_422()
    {
        var warehouse = _w.AddWarehouse(active: false);

        var act = () => Sut().Handle(new DeactivateWarehouseCommand(warehouse.Id), default);

        (await act.Should().ThrowAsync<DomainException>()).Which.Code.Should().Be("WAREHOUSE_ALREADY_INACTIVE");
    }

    [Fact]
    public async Task A_missing_warehouse_is_a_404()
    {
        var act = () => Sut().Handle(new DeactivateWarehouseCommand(Guid.NewGuid()), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}