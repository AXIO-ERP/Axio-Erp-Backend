using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Domain.UnitTests.Inventory;

public class MoneyTests
{
    [Fact]
    public void Accepts_zero_and_four_decimal_places()
    {
        Money.Create(0m).Amount.Should().Be(0m);
        Money.Create(19.9999m).Amount.Should().Be(19.9999m);
    }

    [Theory]
    [InlineData("-0.01", "MONEY_NEGATIVE")]
    [InlineData("1.23456", "MONEY_PRECISION")]
    [InlineData("100000000000000", "MONEY_TOO_LARGE")]
    public void Rejects_invalid_amounts(string amount, string code)
    {
        var act = () => Money.Create(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture));
        act.Should().Throw<DomainException>().Which.Code.Should().Be(code);
    }

    [Fact]
    public void Equal_amounts_are_equal() => Money.Create(5m).Should().Be(Money.Create(5.0000m));
}

public class SkuTests
{
    [Theory]
    [InlineData(" ab-12 ", "AB-12")]
    [InlineData("usb_c.cable", "USB_C.CABLE")]
    public void Create_trims_and_upper_cases(string raw, string expected) => Sku.Create(raw).Value.Should().Be(expected);

    [Theory]
    [InlineData(null, "SKU_REQUIRED")]
    [InlineData("   ", "SKU_REQUIRED")]
    [InlineData("AB 12", "SKU_INVALID")]
    [InlineData("AB#12", "SKU_INVALID")]
    [InlineData("ÄB-12", "SKU_INVALID")]
    public void Rejects_blank_or_bad_characters(string? raw, string code)
    {
        var act = () => Sku.Create(raw);
        act.Should().Throw<DomainException>().Which.Code.Should().Be(code);
    }

    [Fact]
    public void Rejects_more_than_50_characters()
    {
        var act = () => Sku.Create(new string('A', Sku.MaxLength + 1));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("SKU_TOO_LONG");
        Sku.Create(new string('A', Sku.MaxLength)).Value.Should().HaveLength(Sku.MaxLength);
    }

    [Fact]
    public void Equal_values_are_equal() => Sku.Create("ab-1").Should().Be(Sku.Create("AB-1"));
}

public class BarcodeTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_means_no_barcode(string? raw) => Barcode.CreateOptional(raw).Should().BeNull();

    [Fact]
    public void Keeps_the_case_it_was_given() => Barcode.CreateOptional(" 5901234123457-a ")!.Value.Should().Be("5901234123457-a");

    [Theory]
    [InlineData("1234 5678", "BARCODE_INVALID")]
    [InlineData("12_34", "BARCODE_INVALID")]
    public void Rejects_bad_characters(string raw, string code)
    {
        var act = () => Barcode.CreateOptional(raw);
        act.Should().Throw<DomainException>().Which.Code.Should().Be(code);
    }

    [Fact]
    public void Rejects_more_than_64_characters()
    {
        var act = () => Barcode.CreateOptional(new string('1', Barcode.MaxLength + 1));
        act.Should().Throw<DomainException>().Which.Code.Should().Be("BARCODE_TOO_LONG");
    }
}

public class QuantityTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Must_be_greater_than_zero(int value)
    {
        var act = () => Quantity.Create(value);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("QUANTITY_INVALID");
    }

    [Fact]
    public void Holds_the_value() => Quantity.Create(7).Value.Should().Be(7);
}
