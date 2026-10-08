using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

public sealed class WarehouseCode : ValueObject
{
    public const int MaxLength = 20;

    public string Value { get; }

    private WarehouseCode(string value) => Value = value;

    public static WarehouseCode Create(string? raw)
    {
        var value = raw?.Trim().ToUpperInvariant();

        if (string.IsNullOrEmpty(value))
            throw new DomainException("WAREHOUSE_CODE_REQUIRED", "Warehouse code is required.");

        if (value.Length > MaxLength)
            throw new DomainException("WAREHOUSE_CODE_TOO_LONG", $"Warehouse code must be at most {MaxLength} characters.");

        if (!value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new DomainException("WAREHOUSE_CODE_INVALID", "Warehouse code may contain only letters, digits and hyphens.");

        return new WarehouseCode(value);
    }

    protected override IEnumerable<object?> GetEqualityComponents() { yield return Value; }

    public override string ToString() => Value;
}
