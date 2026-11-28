using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>
/// The code printed on a product's label (EAN, UPC, Code 128 ...). Case is preserved because some symbologies are case-sensitive.
/// Reading a QR code is the frontend's job (design 36); the backend only stores and looks up the text.
/// </summary>
public sealed class Barcode : ValueObject
{
    public const int MaxLength = 64;                              // Schema v2: nvarchar(64)

    public string Value { get; }

    private Barcode(string value) => Value = value;

    /// <summary>Blank means "this product has no barcode" and returns null; anything else must be valid.</summary>
    public static Barcode? CreateOptional(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return null;

        if (value.Length > MaxLength)
            throw new DomainException("BARCODE_TOO_LONG", $"Barcode must be at most {MaxLength} characters.");

        if (!value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new DomainException("BARCODE_INVALID", "Barcode may contain only letters, digits and hyphens.");

        return new Barcode(value);
    }

    protected override IEnumerable<object?> GetEqualityComponents() { yield return Value; }

    public override string ToString() => Value;
}
