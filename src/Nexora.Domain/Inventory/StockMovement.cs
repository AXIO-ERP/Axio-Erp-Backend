using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>Schema v2: tinyint 0 = Receipt, 1 = SaleDeduction, 2 = Transfer, 3 = Adjustment, 4 = Reservation, 5 = ReservationRelease.</summary>
public enum MovementType : byte
{
    Receipt = 0,
    SaleDeduction = 1,
    Transfer = 2,
    Adjustment = 3,
    Reservation = 4,
    ReservationRelease = 5
}

public static class MovementTypeExtensions
{
    /// <summary>
    /// Types 0-3 change what is physically on the shelf and add up to QuantityOnHand. Types 4-5 are informational:
    /// they record promises, so they are left out of the on-hand sum (Schema v2).
    /// </summary>
    public static bool ChangesOnHand(this MovementType type) => type is >= MovementType.Receipt and <= MovementType.Adjustment;
}

/// <summary>
/// One line of the append-only ledger (design 7.4): never updated, never deleted. A mistake is corrected by a NEW row
/// with the opposite sign. Every row names the document that caused it (ReferenceType + ReferenceId), so no quantity
/// ever changes "by itself". There is no method here that changes a row, on purpose.
/// </summary>
public sealed class StockMovement : Entity<Guid>
{
    public const int ReferenceTypeMaxLength = 50;                 // Schema v2: nvarchar(50)

    private StockMovement() { ReferenceType = null!; }            // EF Core only

    private StockMovement(Guid id) : base(id) { ReferenceType = null!; }

    public Guid ProductId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public MovementType MovementType { get; private set; }
    public int Quantity { get; private set; }                     // signed: + in, - out
    public Guid? BatchId { get; private set; }
    public Guid? SerialNumberId { get; private set; }
    public string ReferenceType { get; private set; }
    public Guid ReferenceId { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    public static StockMovement Create(MovementType type, Guid productId, Guid warehouseId, int signedQuantity,
        Guid? batchId, Guid? serialNumberId, string referenceType, Guid referenceId, DateTime occurredAtUtc)
    {
        if (!Enum.IsDefined(type)) throw new DomainException("MOVEMENT_TYPE_INVALID", "Unknown movement type.");
        if (productId == Guid.Empty || warehouseId == Guid.Empty) throw new DomainException("MOVEMENT_INVALID", "A movement needs a product and a warehouse.");
        if (signedQuantity == 0) throw new DomainException("MOVEMENT_QUANTITY_INVALID", "A movement cannot be zero.");

        // The sign must agree with the meaning of the type, so the ledger can never contradict itself.
        var signOk = type switch
        {
            MovementType.Receipt or MovementType.Reservation => signedQuantity > 0,
            MovementType.SaleDeduction or MovementType.ReservationRelease => signedQuantity < 0,
            _ => true                                              // Transfer and Adjustment go both ways
        };
        if (!signOk)
            throw new DomainException("MOVEMENT_SIGN_INVALID", $"A {type} movement has the wrong sign.");

        var reference = referenceType?.Trim();
        if (string.IsNullOrEmpty(reference) || reference.Length > ReferenceTypeMaxLength)
            throw new DomainException("MOVEMENT_REFERENCE_INVALID", "Every movement names the document that caused it.");
        if (referenceId == Guid.Empty)
            throw new DomainException("MOVEMENT_REFERENCE_INVALID", "Every movement names the document that caused it.");

        return new StockMovement(SequentialGuid.New())
        {
            ProductId = productId,
            WarehouseId = warehouseId,
            MovementType = type,
            Quantity = signedQuantity,
            BatchId = batchId,
            SerialNumberId = serialNumberId,
            ReferenceType = reference,
            ReferenceId = referenceId,
            OccurredAtUtc = occurredAtUtc
        };
    }
}
