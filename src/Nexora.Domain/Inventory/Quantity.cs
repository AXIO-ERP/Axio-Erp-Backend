using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>
/// "How many units": a whole number greater than zero. The direction of a change (in or out) is decided by the
/// operation that receives the Quantity (Add, Remove, Reserve ...), never by a sign. Schema v2 has no unit-of-measure
/// column, so there is no unit here: every product is counted in pieces.
/// </summary>
public sealed class Quantity : ValueObject
{
    public int Value { get; }

    private Quantity(int value) => Value = value;

    public static Quantity Create(int value)
    {
        if (value <= 0)
            throw new DomainException("QUANTITY_INVALID", "Quantity must be greater than zero.");

        return new Quantity(value);
    }

    protected override IEnumerable<object?> GetEqualityComponents() { yield return Value; }

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
