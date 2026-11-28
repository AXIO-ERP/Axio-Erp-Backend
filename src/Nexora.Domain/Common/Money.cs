namespace Nexora.Domain.Common;

/// <summary>
/// An amount of money. Nexora runs on ONE currency (design A-9), so this type carries no currency of its own:
/// the ISO code the schema asks for lives in a CurrencyCode column on the owning row. When multi-currency arrives
/// this is the single place that grows a currency. Nexora has no negative prices, so negative amounts are rejected.
/// </summary>
public sealed class Money : ValueObject
{
    public const int Scale = 4;                                   // Schema v2: decimal(18,4)
    public const decimal MaxAmount = 99_999_999_999_999.9999m;    // 14 digits before the point, 4 after

    public decimal Amount { get; }

    private Money(decimal amount) => Amount = amount;

    public static Money Zero { get; } = new(0m);

    public static Money Create(decimal amount)
    {
        if (amount < 0)
            throw new DomainException("MONEY_NEGATIVE", "An amount of money cannot be negative.");

        if (decimal.Round(amount, Scale) != amount)
            throw new DomainException("MONEY_PRECISION", $"An amount of money has at most {Scale} decimal places.");

        if (amount > MaxAmount)
            throw new DomainException("MONEY_TOO_LARGE", "The amount is too large.");

        return new Money(amount);
    }

    protected override IEnumerable<object?> GetEqualityComponents() { yield return Amount; }

    public override string ToString() => Amount.ToString("0.00##", System.Globalization.CultureInfo.InvariantCulture);
}
