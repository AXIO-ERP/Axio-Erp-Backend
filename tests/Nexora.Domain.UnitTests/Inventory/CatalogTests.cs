using System.Reflection;

using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Inventory;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.UnitTests.Inventory;

public class CategoryTests
{
    /// <summary>An identity key is assigned by SQL Server on insert. Tests stand in for that with reflection.</summary>
    private static Category WithId(Category category, int id)
    {
        typeof(Entity<int>).GetProperty(nameof(Entity<int>.Id))!.SetValue(category, id);
        return category;
    }

    // Tree:  1 Electronics -> 2 Phones -> 3 Accessories      4 Furniture
    private static readonly IReadOnlyDictionary<int, int?> Tree = new Dictionary<int, int?> { [1] = null, [2] = 1, [3] = 2, [4] = null };

    [Fact]
    public void Create_trims_the_name()
    {
        var c = Category.Create("  Phones ", 1);
        c.Name.Should().Be("Phones");
        c.ParentCategoryId.Should().Be(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_rejects_blank_name(string name)
    {
        var act = () => Category.Create(name, null);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_NAME_INVALID");
    }

    [Fact]
    public void Create_rejects_a_name_over_100_characters()
    {
        var act = () => Category.Create(new string('x', Category.NameMaxLength + 1), null);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_NAME_INVALID");
    }

    [Fact]
    public void Moving_under_an_unrelated_category_works()
    {
        var phones = WithId(Category.Create("Phones", 1), 2);
        phones.MoveTo(4, Tree);
        phones.ParentCategoryId.Should().Be(4);
    }

    [Fact]
    public void Moving_to_the_top_works()
    {
        var phones = WithId(Category.Create("Phones", 1), 2);
        phones.MoveTo(null, Tree);
        phones.ParentCategoryId.Should().BeNull();
    }

    [Fact]
    public void A_category_cannot_be_its_own_parent()
    {
        var phones = WithId(Category.Create("Phones", 1), 2);
        var act = () => phones.MoveTo(2, Tree);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_CYCLE");
    }

    [Fact]
    public void A_category_cannot_move_under_its_own_descendant()
    {
        var electronics = WithId(Category.Create("Electronics", null), 1);
        var act = () => electronics.MoveTo(3, Tree);          // 3 is a grandchild of 1
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_CYCLE");
    }

    [Fact]
    public void An_unknown_parent_is_rejected()
    {
        var phones = WithId(Category.Create("Phones", 1), 2);
        var act = () => phones.MoveTo(99, Tree);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_PARENT_INVALID");
    }

    [Fact]
    public void A_corrupted_loop_in_the_data_cannot_hang_the_check()
    {
        var loop = new Dictionary<int, int?> { [1] = 2, [2] = 1, [5] = null };      // 1 and 2 point at each other
        var five = WithId(Category.Create("Five", null), 5);
        var act = () => five.MoveTo(1, loop);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_CYCLE");
    }
}

public class ProductTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid User = Guid.NewGuid();

    private static Product NewProduct(bool batches = false, bool serials = false) => Product.Create(
        Sku.Create("lap-001"), " Laptop 14 ", 7, Barcode.CreateOptional("5901234123457"),
        Money.Create(999.99m), Money.Create(700m), 5, batches, serials, Now, User);

    [Fact]
    public void Create_builds_an_active_product_and_raises_ProductCreated()
    {
        var p = NewProduct();

        p.Id.Should().NotBe(Guid.Empty);
        p.Sku.Value.Should().Be("LAP-001");
        p.Name.Should().Be("Laptop 14");
        p.CurrencyCode.Should().Be("USD");
        p.IsActive.Should().BeTrue();
        p.IsDeleted.Should().BeFalse();
        p.CreatedAtUtc.Should().Be(Now);
        p.CreatedByUserId.Should().Be(User);
        p.ModifiedAtUtc.Should().BeNull();
        p.DomainEvents.Should().ContainSingle(e => e is ProductCreated);
    }

    [Fact]
    public void Create_rejects_a_blank_name()
    {
        var act = () => Product.Create(Sku.Create("A"), " ", 1, null, Money.Zero, Money.Zero, 0, false, false, Now, User);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_NAME_INVALID");
    }

    [Fact]
    public void Create_requires_a_category()
    {
        var act = () => Product.Create(Sku.Create("A"), "x", 0, null, Money.Zero, Money.Zero, 0, false, false, Now, User);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("CATEGORY_REQUIRED");
    }

    [Fact]
    public void Create_rejects_a_negative_minimum_stock()
    {
        var act = () => Product.Create(Sku.Create("A"), "x", 1, null, Money.Zero, Money.Zero, -1, false, false, Now, User);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("MIN_STOCK_INVALID");
    }

    [Fact]
    public void UpdateDetails_changes_the_fields_and_stamps_who_and_when()
    {
        var p = NewProduct();
        var later = Now.AddHours(1);
        var editor = Guid.NewGuid();

        p.UpdateDetails("Laptop 15", 8, null, 10, later, editor);

        p.Name.Should().Be("Laptop 15");
        p.CategoryId.Should().Be(8);
        p.Barcode.Should().BeNull();
        p.MinStockLevel.Should().Be(10);
        p.ModifiedAtUtc.Should().Be(later);
        p.ModifiedByUserId.Should().Be(editor);
        p.Sku.Value.Should().Be("LAP-001");                   // the SKU never changes
    }

    [Fact]
    public void ChangePricing_replaces_price_and_cost()
    {
        var p = NewProduct();
        p.ChangePricing(Money.Create(1200m), Money.Create(800m), Now.AddDays(1), User);
        p.UnitPrice.Amount.Should().Be(1200m);
        p.UnitCost.Amount.Should().Be(800m);
    }

    [Fact]
    public void Deactivate_then_Activate_round_trips_and_double_calls_throw()
    {
        var p = NewProduct();

        p.Deactivate(Now, User);
        p.IsActive.Should().BeFalse();
        var again = () => p.Deactivate(Now, User);
        again.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_ALREADY_INACTIVE");

        p.Activate(Now, User);
        p.IsActive.Should().BeTrue();
        var twice = () => p.Activate(Now, User);
        twice.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_ALREADY_ACTIVE");
    }

    [Fact]
    public void MarkDeleted_hides_the_product_and_freezes_it()
    {
        var p = NewProduct();

        p.MarkDeleted(Now, User);

        p.IsDeleted.Should().BeTrue();
        p.IsActive.Should().BeFalse();
        var edit = () => p.UpdateDetails("x", 1, null, 0, Now, User);
        edit.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_DELETED");
        var again = () => p.MarkDeleted(Now, User);
        again.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_DELETED");
    }

    // ── Design 7.4: batch/serial references on every physical movement ──────────────────────────────
    private static readonly Guid Batch = Guid.NewGuid();
    private static readonly Guid Serial = Guid.NewGuid();

    [Fact]
    public void A_plain_product_accepts_no_references()
    {
        var p = NewProduct();
        var ok = () => p.EnsureTrackingReferences(null, null, 25);
        ok.Should().NotThrow();
    }

    [Fact]
    public void A_plain_product_refuses_a_batch_or_a_serial()
    {
        var p = NewProduct();
        var batch = () => p.EnsureTrackingReferences(Batch, null, 1);
        batch.Should().Throw<DomainException>().Which.Code.Should().Be("BATCH_NOT_TRACKED");
        var serial = () => p.EnsureTrackingReferences(null, Serial, 1);
        serial.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_NOT_TRACKED");
    }

    [Fact]
    public void A_batch_tracked_product_requires_a_batch()
    {
        var p = NewProduct(batches: true);
        var missing = () => p.EnsureTrackingReferences(null, null, 10);
        missing.Should().Throw<DomainException>().Which.Code.Should().Be("BATCH_REQUIRED");
        var ok = () => p.EnsureTrackingReferences(Batch, null, 10);
        ok.Should().NotThrow();
    }

    [Fact]
    public void A_serial_tracked_product_requires_a_serial_and_moves_one_unit_at_a_time()
    {
        var p = NewProduct(serials: true);
        var missing = () => p.EnsureTrackingReferences(null, null, 1);
        missing.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_REQUIRED");
        var many = () => p.EnsureTrackingReferences(null, Serial, 2);
        many.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_QUANTITY_INVALID");

        var plus = () => p.EnsureTrackingReferences(null, Serial, 1);
        plus.Should().NotThrow();
        var minus = () => p.EnsureTrackingReferences(null, Serial, -1);
        minus.Should().NotThrow();                             // direction is the caller's business; magnitude must be 1
    }

    [Fact]
    public void A_product_tracking_both_requires_both()
    {
        var p = NewProduct(batches: true, serials: true);
        var onlyBatch = () => p.EnsureTrackingReferences(Batch, null, 1);
        onlyBatch.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_REQUIRED");
        var both = () => p.EnsureTrackingReferences(Batch, Serial, 1);
        both.Should().NotThrow();
    }

    [Fact]
    public void Batches_and_serials_can_only_be_created_for_products_that_track_them()
    {
        var plain = NewProduct();
        var b = () => plain.EnsureTracksBatches();
        b.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_NOT_BATCH_TRACKED");
        var s = () => plain.EnsureTracksSerials();
        s.Should().Throw<DomainException>().Which.Code.Should().Be("PRODUCT_NOT_SERIAL_TRACKED");

        var ok = () => NewProduct(batches: true, serials: true).EnsureTracksBatches();
        ok.Should().NotThrow();
    }
}

public class BatchTests
{
    private static readonly Guid ProductId = Guid.NewGuid();
    private static readonly DateOnly Received = new(2026, 10, 1);

    [Fact]
    public void Create_normalizes_the_number()
    {
        var b = Batch.Create(ProductId, " lot-42 ", Received, new DateOnly(2027, 1, 31));
        b.BatchNumber.Should().Be("LOT-42");
        b.ExpirationDate.Should().Be(new DateOnly(2027, 1, 31));
    }

    [Fact]
    public void A_batch_cannot_expire_before_it_was_received()
    {
        var act = () => Batch.Create(ProductId, "L1", Received, Received.AddDays(-1));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("BATCH_EXPIRY_BEFORE_RECEIPT");
    }

    [Fact]
    public void A_batch_may_expire_on_the_day_it_was_received()
    {
        var act = () => Batch.Create(ProductId, "L1", Received, Received);
        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Number_is_required(string number)
    {
        var act = () => Batch.Create(ProductId, number, Received, null);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("BATCH_NUMBER_INVALID");
    }

    [Fact]
    public void A_batch_is_expired_the_day_after_its_expiration_date()
    {
        var b = Batch.Create(ProductId, "L1", Received, new DateOnly(2026, 12, 31));
        b.IsExpired(new DateOnly(2026, 12, 31)).Should().BeFalse();
        b.IsExpired(new DateOnly(2027, 1, 1)).Should().BeTrue();
    }

    [Fact]
    public void A_batch_without_an_expiration_date_never_expires() =>
        Batch.Create(ProductId, "L1", Received, null).IsExpired(new DateOnly(2099, 1, 1)).Should().BeFalse();
}

public class SerialNumberTests
{
    private static readonly Guid ProductId = Guid.NewGuid();

    [Fact]
    public void Create_normalizes_and_starts_in_stock()
    {
        var s = SerialNumber.Create(ProductId, " sn-0001 ");
        s.SerialValue.Should().Be("SN-0001");
        s.Status.Should().Be(SerialStatus.InStock);
    }

    [Fact]
    public void Value_is_required()
    {
        var act = () => SerialNumber.Create(ProductId, " ");
        act.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_VALUE_INVALID");
    }

    [Fact]
    public void Reserve_then_sell_follows_the_order_lifecycle()
    {
        var s = SerialNumber.Create(ProductId, "A1");
        s.Reserve();
        s.Status.Should().Be(SerialStatus.Reserved);
        s.MarkSold();
        s.Status.Should().Be(SerialStatus.Sold);
    }

    [Fact]
    public void Release_returns_a_reserved_serial_to_stock()
    {
        var s = SerialNumber.Create(ProductId, "A1");
        s.Reserve();
        s.ReleaseReservation();
        s.Status.Should().Be(SerialStatus.InStock);
    }

    [Fact]
    public void A_serial_cannot_be_reserved_twice_or_sold_without_a_reservation()
    {
        var s = SerialNumber.Create(ProductId, "A1");
        var sold = () => s.MarkSold();
        sold.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_NOT_RESERVED");

        s.Reserve();
        var again = () => s.Reserve();
        again.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_NOT_AVAILABLE");
    }

    [Fact]
    public void A_sold_serial_can_never_be_reserved_again()
    {
        var s = SerialNumber.Create(ProductId, "A1");
        s.Reserve();
        s.MarkSold();

        var act = () => s.Reserve();
        act.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_NOT_AVAILABLE");
        s.Status.Should().Be(SerialStatus.Sold);
    }

    [Fact]
    public void Only_a_reserved_serial_can_be_released()
    {
        var s = SerialNumber.Create(ProductId, "A1");
        var act = () => s.ReleaseReservation();
        act.Should().Throw<DomainException>().Which.Code.Should().Be("SERIAL_NOT_RESERVED");
    }
}