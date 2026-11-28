using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>Schema v2: tinyint 0 = InStock, 1 = Sold, 2 = Reserved.</summary>
public enum SerialStatus : byte
{
    InStock = 0,
    Sold = 1,
    Reserved = 2
}

/// <summary>
/// One physical unit with its own identifier. WHERE the unit is lives in the ledger (a +1 movement into a warehouse),
/// not on this row: Schema v2 gives SerialNumbers no warehouse column. Week 3 only ever creates InStock serials; the
/// Reserved and Sold transitions are here (and tested) because Sales (Week 7) drives them.
/// </summary>
public sealed class SerialNumber : Entity<Guid>
{
    public const int ValueMaxLength = 100;                        // Schema v2: nvarchar(100)

    private SerialNumber() { SerialValue = null!; }               // EF Core only

    private SerialNumber(Guid id, Guid productId, string serialValue) : base(id)
    {
        ProductId = productId;
        SerialValue = serialValue;
        Status = SerialStatus.InStock;
    }

    public Guid ProductId { get; private set; }
    public string SerialValue { get; private set; }
    public SerialStatus Status { get; private set; }

    public static SerialNumber Create(Guid productId, string serialValue)
    {
        // Upper-cased so uniqueness does not depend on the database collation.
        var value = serialValue?.Trim().ToUpperInvariant();

        if (productId == Guid.Empty) throw new DomainException("SERIAL_PRODUCT_REQUIRED", "A serial number belongs to a product.");
        if (string.IsNullOrEmpty(value)) throw new DomainException("SERIAL_VALUE_INVALID", "Serial number is required.");
        if (value.Length > ValueMaxLength) throw new DomainException("SERIAL_VALUE_INVALID", $"Serial number must be at most {ValueMaxLength} characters.");

        return new SerialNumber(SequentialGuid.New(), productId, value);
    }

    public void Reserve()
    {
        if (Status != SerialStatus.InStock)
            throw new DomainException("SERIAL_NOT_AVAILABLE", $"Serial number is {Status}, not InStock.");
        Status = SerialStatus.Reserved;
    }

    public void ReleaseReservation()
    {
        if (Status != SerialStatus.Reserved)
            throw new DomainException("SERIAL_NOT_RESERVED", $"Serial number is {Status}, not Reserved.");
        Status = SerialStatus.InStock;
    }

    public void MarkSold()
    {
        // A serial is always reserved by the confirmed order before the invoice sells it (design 7.3).
        if (Status != SerialStatus.Reserved)
            throw new DomainException("SERIAL_NOT_RESERVED", $"Serial number is {Status}; only a Reserved serial can be sold.");
        Status = SerialStatus.Sold;
    }
}
