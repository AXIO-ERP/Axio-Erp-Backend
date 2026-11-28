using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.UnitTests.Inventory;

public class StockItemTests
{
    private static StockItem NewItem(int onHand = 0)
    {
        var item = StockItem.Create(Guid.NewGuid(), Guid.NewGuid());
        if (onHand > 0) item.Add(Quantity.Create(onHand));
        item.ClearDomainEvents();
        return item;
    }

    private static Quantity Q(int n) => Quantity.Create(n);

    [Fact]
    public void A_new_item_is_empty()
    {
        var item = StockItem.Create(Guid.NewGuid(), Guid.NewGuid());
        item.QuantityOnHand.Should().Be(0);
        item.QuantityReserved.Should().Be(0);
        item.Sellable.Should().Be(0);
    }

    [Fact]
    public void An_item_needs_a_product_and_a_warehouse()
    {
        var act = () => StockItem.Create(Guid.Empty, Guid.NewGuid());
        act.Should().Throw<DomainException>().Which.Code.Should().Be("STOCK_ITEM_INVALID");
    }

    [Fact]
    public void Add_increases_on_hand_and_raises_StockLevelChanged_with_the_new_balance()
    {
        var item = NewItem();

        item.Add(Q(10));

        item.QuantityOnHand.Should().Be(10);
        var changed = item.DomainEvents.Single().Should().BeOfType<StockLevelChanged>().Subject;
        changed.QuantityOnHand.Should().Be(10);
        changed.QuantityReserved.Should().Be(0);
    }

    [Fact]
    public void Remove_takes_stock_out_down_to_zero()
    {
        var item = NewItem(10);
        item.Remove(Q(10));
        item.QuantityOnHand.Should().Be(0);
    }

    [Fact]
    public void Remove_cannot_take_more_than_is_on_hand()
    {
        var item = NewItem(10);
        var act = () => item.Remove(Q(11));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("INSUFFICIENT_STOCK");
        item.QuantityOnHand.Should().Be(10);                  // a failed operation changes nothing
        item.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Remove_cannot_touch_stock_promised_to_an_order()
    {
        var item = NewItem(10);
        item.Reserve(Q(4));

        var act = () => item.Remove(Q(7));                    // 10 on hand, but only 6 are sellable
        act.Should().Throw<DomainException>().Which.Code.Should().Be("INSUFFICIENT_STOCK");

        item.Remove(Q(6));                                    // exactly the sellable part is fine
        item.QuantityOnHand.Should().Be(4);
        item.QuantityReserved.Should().Be(4);
    }

    [Fact]
    public void Reserve_does_not_deduct_it_only_promises()
    {
        var item = NewItem(10);

        item.Reserve(Q(3));

        item.QuantityOnHand.Should().Be(10);                  // design 7.3: nothing has left the building
        item.QuantityReserved.Should().Be(3);
        item.Sellable.Should().Be(7);
    }

    [Fact]
    public void The_last_unit_can_be_reserved_once()
    {
        var item = NewItem(1);
        item.Reserve(Q(1));

        var second = () => item.Reserve(Q(1));
        second.Should().Throw<DomainException>().Which.Code.Should().Be("INSUFFICIENT_STOCK");
    }

    [Fact]
    public void Release_gives_the_promise_back()
    {
        var item = NewItem(10);
        item.Reserve(Q(5));
        item.ReleaseReservation(Q(2));
        item.QuantityReserved.Should().Be(3);
        item.Sellable.Should().Be(7);
    }

    [Fact]
    public void Release_cannot_exceed_what_is_reserved()
    {
        var item = NewItem(10);
        item.Reserve(Q(2));
        var act = () => item.ReleaseReservation(Q(3));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("RESERVATION_EXCEEDS_RESERVED");
    }

    [Fact]
    public void Add_refuses_to_overflow_an_int()
    {
        var item = NewItem();
        item.Add(Q(int.MaxValue));
        var act = () => item.Add(Q(1));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("STOCK_OVERFLOW");
    }

    /// <summary>
    /// The invariants of design 7.4, attacked at random: whatever sequence of operations is tried (and however many are
    /// refused), OnHand is never negative and Reserved is never negative or above OnHand.
    /// </summary>
    [Fact]
    public void Random_operations_never_break_the_invariants()
    {
        var random = new Random(20261019);
        var item = NewItem();
        int accepted = 0, refused = 0;

        for (var i = 0; i < 5000; i++)
        {
            var q = Q(random.Next(1, 13));
            try
            {
                switch (random.Next(4))
                {
                    case 0: item.Add(q); break;
                    case 1: item.Remove(q); break;
                    case 2: item.Reserve(q); break;
                    default: item.ReleaseReservation(q); break;
                }
                accepted++;
            }
            catch (DomainException) { refused++; }

            item.QuantityOnHand.Should().BeGreaterThan(-1);
            item.QuantityReserved.Should().BeGreaterThan(-1);
            (item.QuantityReserved <= item.QuantityOnHand).Should().BeTrue($"after step {i}: reserved {item.QuantityReserved} > on hand {item.QuantityOnHand}");
        }

        accepted.Should().BeGreaterThan(1000);                // the run really exercised both outcomes
        refused.Should().BeGreaterThan(100);
    }
}

public class StockMovementTests
{
    private static readonly Guid P = Guid.NewGuid(), W = Guid.NewGuid(), Ref = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);

    private static StockMovement Make(MovementType type, int qty, string reference = "StockAdjustment", Guid? referenceId = null) =>
        StockMovement.Create(type, P, W, qty, null, null, reference, referenceId ?? Ref, Now);

    [Theory]
    [InlineData(MovementType.Receipt, 5, true)]
    [InlineData(MovementType.Receipt, -5, false)]
    [InlineData(MovementType.SaleDeduction, -5, true)]
    [InlineData(MovementType.SaleDeduction, 5, false)]
    [InlineData(MovementType.Transfer, 5, true)]
    [InlineData(MovementType.Transfer, -5, true)]
    [InlineData(MovementType.Adjustment, 5, true)]
    [InlineData(MovementType.Adjustment, -5, true)]
    [InlineData(MovementType.Reservation, 5, true)]
    [InlineData(MovementType.Reservation, -5, false)]
    [InlineData(MovementType.ReservationRelease, -5, true)]
    [InlineData(MovementType.ReservationRelease, 5, false)]
    public void The_sign_must_agree_with_the_type(MovementType type, int qty, bool valid)
    {
        var act = () => Make(type, qty);
        if (valid) act.Should().NotThrow();
        else act.Should().Throw<DomainException>().Which.Code.Should().Be("MOVEMENT_SIGN_INVALID");
    }

    [Fact]
    public void A_zero_movement_is_refused()
    {
        var act = () => Make(MovementType.Adjustment, 0);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("MOVEMENT_QUANTITY_INVALID");
    }

    [Fact]
    public void Every_movement_names_the_document_that_caused_it()
    {
        var noType = () => Make(MovementType.Adjustment, 1, reference: " ");
        noType.Should().Throw<DomainException>().Which.Code.Should().Be("MOVEMENT_REFERENCE_INVALID");

        var noId = () => Make(MovementType.Adjustment, 1, referenceId: Guid.Empty);
        noId.Should().Throw<DomainException>().Which.Code.Should().Be("MOVEMENT_REFERENCE_INVALID");
    }

    [Fact]
    public void An_unknown_type_is_refused()
    {
        var act = () => Make((MovementType)42, 1);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("MOVEMENT_TYPE_INVALID");
    }

    [Fact]
    public void Only_physical_movements_add_up_to_on_hand()
    {
        MovementType.Receipt.ChangesOnHand().Should().BeTrue();
        MovementType.SaleDeduction.ChangesOnHand().Should().BeTrue();
        MovementType.Transfer.ChangesOnHand().Should().BeTrue();
        MovementType.Adjustment.ChangesOnHand().Should().BeTrue();
        MovementType.Reservation.ChangesOnHand().Should().BeFalse();
        MovementType.ReservationRelease.ChangesOnHand().Should().BeFalse();
    }

    [Fact]
    public void The_ledger_row_exposes_no_way_to_change_it()
    {
        // Immutability by construction: every property has a private setter and the class has no mutating method.
        var type = typeof(StockMovement);
        type.GetProperties().Where(p => p.SetMethod is { IsPublic: true }).Should().BeEmpty("nothing outside may assign a ledger field");
        type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName).Should().BeEmpty("a ledger row has behaviour only at creation");
    }
}

public class StockAdjustmentTests
{
    private static readonly Guid W = Guid.NewGuid(), User = Guid.NewGuid(), P1 = Guid.NewGuid(), P2 = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);

    private static StockAdjustment Make(string reason = "count correction", params AdjustmentLineInput[] lines) =>
        StockAdjustment.Create(W, reason, User, Now, lines.Length > 0 ? lines : [new AdjustmentLineInput(P1, 5, null, null)]);

    [Fact]
    public void Create_normalizes_the_reason_and_keeps_the_lines()
    {
        var a = Make(" count correction ", new AdjustmentLineInput(P1, 5, null, null), new AdjustmentLineInput(P2, -2, null, null));

        a.ReasonCode.Should().Be("COUNT_CORRECTION");
        a.Lines.Should().HaveCount(2);
        a.Lines.All(l => l.StockAdjustmentId == a.Id).Should().BeTrue();
        a.AdjustedByUserId.Should().Be(User);
    }

    [Theory]
    [InlineData("", "ADJUSTMENT_REASON_REQUIRED")]
    [InlineData("   ", "ADJUSTMENT_REASON_REQUIRED")]
    [InlineData("damaged!", "ADJUSTMENT_REASON_INVALID")]
    public void A_reason_is_required_and_must_be_a_code(string reason, string code)
    {
        var act = () => Make(reason);
        act.Should().Throw<DomainException>().Which.Code.Should().Be(code);
    }

    [Fact]
    public void An_adjustment_needs_lines()
    {
        var act = () => StockAdjustment.Create(W, "X", User, Now, []);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("ADJUSTMENT_EMPTY");
    }

    [Fact]
    public void A_line_cannot_change_nothing()
    {
        var act = () => Make("X", new AdjustmentLineInput(P1, 0, null, null));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("ADJUSTMENT_LINE_ZERO");
    }

    [Fact]
    public void The_same_product_batch_and_serial_cannot_appear_twice()
    {
        var batch = Guid.NewGuid();
        var act = () => Make("X", new AdjustmentLineInput(P1, 5, batch, null), new AdjustmentLineInput(P1, -1, batch, null));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("ADJUSTMENT_DUPLICATE_LINE");

        var ok = () => Make("X", new AdjustmentLineInput(P1, 5, batch, null), new AdjustmentLineInput(P1, 5, Guid.NewGuid(), null));
        ok.Should().NotThrow();                                // same product, different batch: two lines
    }

    [Fact]
    public void Too_many_lines_are_refused()
    {
        var lines = Enumerable.Range(0, StockAdjustment.MaxLines + 1).Select(_ => new AdjustmentLineInput(Guid.NewGuid(), 1, null, null)).ToList();
        var act = () => StockAdjustment.Create(W, "X", User, Now, lines);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("ADJUSTMENT_TOO_LARGE");
    }
}

public class StockTransferTests
{
    private static readonly Guid From = Guid.NewGuid(), To = Guid.NewGuid(), User = Guid.NewGuid(), P1 = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 10, 19, 8, 0, 0, DateTimeKind.Utc);

    private static StockTransfer Make(params TransferLineInput[] lines) =>
        StockTransfer.Create(From, To, User, Now, lines.Length > 0 ? lines : [new TransferLineInput(P1, 3, null, null)]);

    [Fact]
    public void A_new_transfer_is_requested_and_not_yet_completed()
    {
        var t = Make();
        t.Status.Should().Be(TransferStatus.Requested);
        t.CompletedAtUtc.Should().BeNull();
        t.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Source_and_destination_must_differ()
    {
        var act = () => StockTransfer.Create(From, From, User, Now, [new TransferLineInput(P1, 1, null, null)]);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("TRANSFER_SAME_WAREHOUSE");
    }

    [Fact]
    public void A_transfer_needs_lines_with_positive_quantities()
    {
        var empty = () => StockTransfer.Create(From, To, User, Now, []);
        empty.Should().Throw<DomainException>().Which.Code.Should().Be("TRANSFER_EMPTY");

        var zero = () => Make(new TransferLineInput(P1, 0, null, null));
        zero.Should().Throw<DomainException>().Which.Code.Should().Be("TRANSFER_LINE_QUANTITY_INVALID");

        var negative = () => Make(new TransferLineInput(P1, -2, null, null));
        negative.Should().Throw<DomainException>().Which.Code.Should().Be("TRANSFER_LINE_QUANTITY_INVALID");
    }

    [Fact]
    public void Duplicate_lines_are_refused()
    {
        var act = () => Make(new TransferLineInput(P1, 1, null, null), new TransferLineInput(P1, 2, null, null));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("TRANSFER_DUPLICATE_LINE");
    }

    [Fact]
    public void Complete_stamps_the_time_and_raises_StockTransferCompleted_once()
    {
        var t = Make(new TransferLineInput(P1, 3, null, null));
        var done = Now.AddMinutes(1);

        t.Complete(done);

        t.Status.Should().Be(TransferStatus.Completed);
        t.CompletedAtUtc.Should().Be(done);
        var evt = t.DomainEvents.Single().Should().BeOfType<StockTransferCompleted>().Subject;
        evt.TransferId.Should().Be(t.Id);
        evt.Lines.Single().Quantity.Should().Be(3);
    }

    [Fact]
    public void A_transfer_cannot_be_completed_twice()
    {
        var t = Make();
        t.Complete(Now);
        var act = () => t.Complete(Now);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("TRANSFER_ALREADY_COMPLETED");
    }
}
