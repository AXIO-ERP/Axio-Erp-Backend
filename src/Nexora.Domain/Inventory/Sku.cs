using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>Stock-keeping unit: the code the business uses to name a product. Trimmed and upper-cased so "ab-1" and "AB-1" are one product.</summary>
public sealed class Sku : ValueObject
{
    public const int MaxLength = 50;                              // Schema v2: nvarchar(50)

    public string Value { get; }

    private Sku(string value) => Value = value;

    public static Sku Create(string? raw)
    {
        var value = raw?.Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(value))
            throw new DomainException("SKU_REQUIRED", "SKU is required.");

        if (value.Length > MaxLength)
            throw new DomainException("SKU_TOO_LONG", $"SKU must be at most {MaxLength} characters.");

        // 🟧 The design fixes the length but not the alphabet. Letters, digits and - _ . keep SKUs printable, URL-safe and scannable.
        if (!value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new DomainException("SKU_INVALID", "SKU may contain only letters, digits, hyphens, underscores and dots.");

        return new Sku(value);
    }

    protected override IEnumerable<object?> GetEqualityComponents() { yield return Value; }

    public override string ToString() => Value;
}
